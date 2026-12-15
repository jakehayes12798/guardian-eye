using System.Security.Cryptography;
using GuardianEye.Core.Import;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Lens.Pets.Models;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Lens.Pets.Services;

/// <summary>Imports filenames from the configured Pending folder into the private content-addressed store.</summary>
public class DocumentStore(
    IDbContextFactory<PetsDbContext> dbFactory,
    string root,
    DocumentFiles? documentFiles = null
)
{
    private readonly DocumentFiles _files = documentFiles ?? new();
    private static readonly Dictionary<string, string> AllowedTypes = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        [".pdf"] = "application/pdf",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".txt"] = "text/plain",
    };

    private const long MaxBytes = 50L * 1024 * 1024;
    private const long MaxImportedContentBytes = 1024 * 1024;

    /// <summary>Stores a small structured import snapshot in the same private content-addressed store.</summary>
    /// <param name="householdId">The household that owns the document.</param>
    /// <param name="subjectId">The pet the snapshot describes.</param>
    /// <param name="fileName">A simple <c>.json</c> file name recorded on the source document.</param>
    /// <param name="content">The snapshot bytes, 1 byte to 1 MiB.</param>
    /// <param name="notes">Optional notes kept on the source document.</param>
    /// <returns>The stored document and whether identical content was already stored.</returns>
    public async Task<(SourceDocument Document, bool AlreadyImported)> ImportJsonAsync(
        Guid householdId,
        Guid subjectId,
        string fileName,
        ReadOnlyMemory<byte> content,
        string? notes
    )
    {
        RequireSimpleFileName(
            fileName,
            "The structured import filename must be a simple file name."
        );
        if (!fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(
                $"The structured import filename '{fileName}' must end in .json.",
                nameof(fileName)
            );
        if (content.Length == 0 || content.Length > MaxImportedContentBytes)
            throw new ToolException(
                $"The structured import contains {content.Length} bytes; it must contain 1 to {MaxImportedContentBytes} bytes. Send only the selected pet's visible medical and weight records."
            );

        return await StoreAsync(
            householdId,
            subjectId,
            "pets",
            fileName,
            "application/json",
            ".json",
            content.ToArray(),
            notes
        );
    }

    /// <summary>Imports one file from the Pending folder into the private store and moves it to Processed.</summary>
    /// <param name="householdId">The household that owns the document.</param>
    /// <param name="subjectId">The subject the document is about, if known.</param>
    /// <param name="domain">The document domain, which names its folder in the store.</param>
    /// <param name="fileName">A file name directly inside the Pending folder.</param>
    /// <param name="notes">Optional notes kept on the source document.</param>
    /// <returns>The stored document and whether identical content was already stored.</returns>
    public async Task<(SourceDocument Document, bool AlreadyImported)> ImportAsync(
        Guid householdId,
        Guid? subjectId,
        string domain,
        string fileName,
        string? notes
    )
    {
        RequireSimpleFileName(
            fileName,
            "Provide a filename directly inside the import Pending folder."
        );

        var pendingRoot = Path.GetFullPath(Path.Combine(root, "Pending"));
        var processedRoot = Path.GetFullPath(Path.Combine(root, "Processed"));
        Directory.CreateDirectory(pendingRoot);
        Directory.CreateDirectory(processedRoot);
        EnsureOrdinaryDirectory(pendingRoot);
        EnsureOrdinaryDirectory(processedRoot);

        var sourcePath = Path.GetFullPath(Path.Combine(pendingRoot, fileName));
        if (
            !sourcePath.StartsWith(
                pendingRoot + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase
            )
        )
            throw new ToolException("The import file must be inside the Pending folder.");

        var info = new FileInfo(sourcePath);
        if (!info.Exists)
            throw new FileNotFoundException("No such file in the Pending folder.", fileName);
        if (
            (info.Attributes & FileAttributes.ReparsePoint) != 0
            || info.ResolveLinkTarget(returnFinalTarget: true) is not null
        )
            throw new ToolException("Symbolic links and reparse points are not accepted.");
        if (!AllowedTypes.TryGetValue(info.Extension, out var contentType))
            throw new ToolException(
                $"Unsupported file type '{info.Extension}'. Allowed: {string.Join(", ", AllowedTypes.Keys)}"
            );

        // Read once so the hash and stored copy are guaranteed to describe identical bytes.
        byte[] bytes;
        await using (
            var input = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.None,
                81920,
                useAsync: true
            )
        )
        await using (var buffer = new MemoryStream())
        {
            var chunk = new byte[81920];
            int read;
            while ((read = await input.ReadAsync(chunk)) > 0)
            {
                if (buffer.Length + read > MaxBytes)
                    throw new ToolException("File is larger than 50 MB.");
                await buffer.WriteAsync(chunk.AsMemory(0, read));
            }
            bytes = buffer.ToArray();
        }

        var (doc, alreadyImported) = await StoreAsync(
            householdId,
            subjectId,
            domain,
            info.Name,
            contentType,
            info.Extension.ToLowerInvariant(),
            bytes,
            notes
        );
        if (_files.EncryptionEnabled)
            File.Delete(sourcePath);
        else
            MoveToProcessed(sourcePath, processedRoot, fileName);
        return (doc, alreadyImported);
    }

    /// <summary>Reads a stored document back from the private store, verifying it against the SHA-256 recorded when it was imported.</summary>
    /// <param name="document">The stored source document to read.</param>
    /// <returns>The document's original bytes.</returns>
    /// <exception cref="ToolException">The stored copy is missing, unreadable or does not match its recorded hash.</exception>
    public async Task<byte[]> ReadAsync(SourceDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        try
        {
            return await _files.ReadAsync(
                DocumentFiles.ResolveStoredPath(root, document.StoragePath),
                document.Sha256
            );
        }
        catch (Exception ex) when (ex is IOException or DocumentFileException)
        {
            throw new ToolException(
                $"The stored copy of '{document.FileName}' (document {document.Id}) could not be read from the private document store: {ex.Message} Restore it from a backup (docs/disaster-recovery.md) or import the original file again, then retry."
            );
        }
    }

    /// <summary>
    /// The one place a document becomes a stored source document: hash, deduplicate per household, write the
    /// content-addressed file (never overwriting different bytes), record the row and audit it.
    /// </summary>
    private async Task<(SourceDocument Document, bool AlreadyImported)> StoreAsync(
        Guid householdId,
        Guid? subjectId,
        string domain,
        string fileName,
        string contentType,
        string extension,
        byte[] bytes,
        string? notes
    )
    {
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        await using var db = await dbFactory.CreateDbContextAsync();
        var existing = await db.SourceDocuments.FirstOrDefaultAsync(d =>
            d.HouseholdId == householdId && d.Sha256 == hash
        );
        if (existing is not null)
        {
            if (_files.EncryptionEnabled)
                await _files.VerifyOrRestoreAsync(root, existing.StoragePath, bytes, hash);
            var before = new
            {
                existing.Id,
                existing.SubjectId,
                existing.FileName,
                existing.Sha256,
            };
            if (existing.SubjectId is null && subjectId is not null)
                existing.SubjectId = subjectId;
            PetAudit.Add(
                db,
                "deduplicated",
                "source_document",
                existing.Id,
                subjectId,
                before,
                new
                {
                    existing.Id,
                    existing.SubjectId,
                    existing.FileName,
                    existing.Sha256,
                }
            );
            await db.SaveChangesAsync();
            return (existing, true);
        }

        var domainRoot = Path.GetFullPath(Path.Combine(root, domain));
        var destinationFolder = Path.GetFullPath(Path.Combine(domainRoot, hash[..2]));
        Directory.CreateDirectory(destinationFolder);
        EnsureOrdinaryDirectory(domainRoot);
        EnsureOrdinaryDirectory(destinationFolder);
        var relative = Path.Combine(domain, hash[..2], hash + extension);
        var destination = Path.GetFullPath(Path.Combine(root, relative));
        if (
            !destination.StartsWith(
                domainRoot + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase
            )
        )
            throw new InvalidOperationException(
                $"The stored file path '{destination}' escaped the private '{domain}' document folder."
            );

        await _files.WriteAsync(destination, bytes, hash);

        var doc = new SourceDocument
        {
            HouseholdId = householdId,
            SubjectId = subjectId,
            Domain = domain,
            FileName = fileName,
            ContentType = contentType,
            Sha256 = hash,
            SizeBytes = bytes.LongLength,
            StoragePath = relative.Replace('\\', '/'),
            Notes = notes,
        };
        db.SourceDocuments.Add(doc);
        PetAudit.Add(
            db,
            "imported",
            "source_document",
            doc.Id,
            subjectId,
            new { },
            new
            {
                doc.Id,
                doc.FileName,
                doc.ContentType,
                doc.Sha256,
                doc.SizeBytes,
            }
        );
        await db.SaveChangesAsync();
        return (doc, false);
    }

    private static void RequireSimpleFileName(string fileName, string message)
    {
        if (
            string.IsNullOrWhiteSpace(fileName)
            || Path.IsPathRooted(fileName)
            || fileName is "." or ".."
            || fileName.Contains('/')
            || fileName.Contains('\\')
            || fileName.Contains(':')
            || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal)
        )
            throw new ArgumentException(message, nameof(fileName));
    }

    private static void EnsureOrdinaryDirectory(string path)
    {
        var info = new DirectoryInfo(path);
        if (
            (info.Attributes & FileAttributes.ReparsePoint) != 0
            || info.ResolveLinkTarget(returnFinalTarget: true) is not null
        )
            throw new InvalidOperationException(
                $"Import directory '{path}' must not be a symbolic link or reparse point."
            );
    }

    private static void MoveToProcessed(string sourcePath, string processedRoot, string fileName)
    {
        var destination = Path.Combine(
            processedRoot,
            $"{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}-{fileName}"
        );
        File.Move(sourcePath, destination);
    }
}
