using System.Security.Cryptography;
using System.Text.Json;
using GuardianEye.Core.Auditing;
using GuardianEye.Data;
using GuardianEye.Lens.Pets.Models;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Lens.Pets.Services;

/// <summary>Imports filenames from the configured Pending folder into the private content-addressed store.</summary>
public class DocumentStore(IDbContextFactory<PetsDbContext> dbFactory, string root)
{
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
    public async Task<(SourceDocument Document, bool AlreadyImported)> ImportJsonAsync(
        Guid householdId,
        Guid subjectId,
        string fileName,
        ReadOnlyMemory<byte> content,
        string? notes
    )
    {
        if (
            string.IsNullOrWhiteSpace(fileName)
            || Path.IsPathRooted(fileName)
            || fileName is "." or ".."
            || fileName.Contains('/')
            || fileName.Contains('\\')
            || fileName.Contains(':')
            || !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal)
            || !fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
        )
            throw new ArgumentException(
                "The structured import filename must be a simple .json filename.",
                nameof(fileName)
            );
        if (content.Length == 0 || content.Length > MaxImportedContentBytes)
            throw new InvalidOperationException(
                $"The structured import contains {content.Length} bytes; it must contain 1 to {MaxImportedContentBytes} bytes. Send only the selected pet's visible medical and weight records."
            );

        var bytes = content.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var domainRoot = Path.GetFullPath(Path.Combine(root, "pets"));
        var destinationFolder = Path.GetFullPath(Path.Combine(domainRoot, hash[..2]));
        Directory.CreateDirectory(domainRoot);
        EnsureOrdinaryDirectory(domainRoot);
        Directory.CreateDirectory(destinationFolder);
        EnsureOrdinaryDirectory(destinationFolder);

        var relative = Path.Combine("pets", hash[..2], hash + ".json");
        var destination = Path.GetFullPath(Path.Combine(root, relative));
        if (
            !destination.StartsWith(
                domainRoot + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase
            )
        )
            throw new InvalidOperationException(
                "The structured import destination escaped the private pets document folder."
            );

        await using var db = await dbFactory.CreateDbContextAsync();
        var existing = await db.SourceDocuments.FirstOrDefaultAsync(d =>
            d.HouseholdId == householdId && d.Sha256 == hash
        );
        if (existing is not null)
        {
            var before = new
            {
                existing.Id,
                existing.SubjectId,
                existing.FileName,
                existing.Sha256,
            };
            if (existing.SubjectId is null)
                existing.SubjectId = subjectId;
            AddImportAudit(
                db,
                existing.Id,
                subjectId,
                before,
                new
                {
                    existing.Id,
                    existing.SubjectId,
                    existing.FileName,
                    existing.Sha256,
                },
                "deduplicated"
            );
            await db.SaveChangesAsync();
            return (existing, true);
        }

        if (File.Exists(destination))
        {
            var destinationInfo = new FileInfo(destination);
            if (
                (destinationInfo.Attributes & FileAttributes.ReparsePoint) != 0
                || destinationInfo.ResolveLinkTarget(returnFinalTarget: true) is not null
            )
                throw new InvalidOperationException(
                    $"Structured import file '{destination}' must not be a symbolic link or reparse point. Inspect the private document store before retrying."
                );
            var existingBytes = await File.ReadAllBytesAsync(destination);
            if (
                !string.Equals(
                    hash,
                    Convert.ToHexString(SHA256.HashData(existingBytes)).ToLowerInvariant(),
                    StringComparison.Ordinal
                )
            )
                throw new IOException(
                    $"The structured import file '{destination}' already exists with different content; inspect the document store before retrying."
                );
        }
        else
        {
            await using var output = new FileStream(
                destination,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                81920,
                useAsync: true
            );
            await output.WriteAsync(bytes);
        }

        var document = new SourceDocument
        {
            HouseholdId = householdId,
            SubjectId = subjectId,
            Domain = "pets",
            FileName = fileName,
            ContentType = "application/json",
            Sha256 = hash,
            SizeBytes = bytes.LongLength,
            StoragePath = relative.Replace('\\', '/'),
            Notes = notes,
        };
        db.SourceDocuments.Add(document);
        AddImportAudit(
            db,
            document.Id,
            subjectId,
            new { },
            new
            {
                document.Id,
                document.FileName,
                document.ContentType,
                document.Sha256,
                document.SizeBytes,
            },
            "imported"
        );
        await db.SaveChangesAsync();
        return (document, false);
    }

    public async Task<(SourceDocument Document, bool AlreadyImported)> ImportAsync(
        Guid householdId,
        Guid? subjectId,
        string domain,
        string fileName,
        string? notes
    )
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
            throw new ArgumentException(
                "Provide a filename directly inside the import Pending folder.",
                nameof(fileName)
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
            throw new InvalidOperationException(
                "The import file must be inside the Pending folder."
            );

        var info = new FileInfo(sourcePath);
        if (!info.Exists)
            throw new FileNotFoundException("No such file in the Pending folder.", fileName);
        if (
            (info.Attributes & FileAttributes.ReparsePoint) != 0
            || info.ResolveLinkTarget(returnFinalTarget: true) is not null
        )
            throw new InvalidOperationException(
                "Symbolic links and reparse points are not accepted."
            );
        if (!AllowedTypes.TryGetValue(info.Extension, out var contentType))
            throw new InvalidOperationException(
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
                    throw new InvalidOperationException("File is larger than 50 MB.");
                await buffer.WriteAsync(chunk.AsMemory(0, read));
            }
            bytes = buffer.ToArray();
        }

        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        await using var db = await dbFactory.CreateDbContextAsync();
        var existing = await db.SourceDocuments.FirstOrDefaultAsync(d =>
            d.HouseholdId == householdId && d.Sha256 == hash
        );
        if (existing is not null)
        {
            var before = new
            {
                existing.Id,
                existing.SubjectId,
                existing.FileName,
                existing.Sha256,
            };
            if (existing.SubjectId is null && subjectId is not null)
                existing.SubjectId = subjectId;
            AddImportAudit(
                db,
                existing.Id,
                subjectId,
                before,
                new
                {
                    existing.Id,
                    existing.SubjectId,
                    existing.FileName,
                    existing.Sha256,
                },
                "deduplicated"
            );
            await db.SaveChangesAsync();
            MoveToProcessed(sourcePath, processedRoot, fileName);
            return (existing, true);
        }

        var relative = Path.Combine(domain, hash[..2], hash + info.Extension.ToLowerInvariant());
        var destination = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllBytesAsync(destination, bytes);

        var doc = new SourceDocument
        {
            HouseholdId = householdId,
            SubjectId = subjectId,
            Domain = domain,
            FileName = info.Name,
            ContentType = contentType,
            Sha256 = hash,
            SizeBytes = bytes.LongLength,
            StoragePath = relative.Replace('\\', '/'),
            Notes = notes,
        };
        db.SourceDocuments.Add(doc);
        AddImportAudit(
            db,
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
            },
            "imported"
        );
        await db.SaveChangesAsync();
        MoveToProcessed(sourcePath, processedRoot, fileName);
        return (doc, false);
    }

    private static void AddImportAudit(
        PetsDbContext db,
        Guid documentId,
        Guid? subjectId,
        object before,
        object after,
        string action
    )
    {
        var identity = AuditContext.Current;
        db.ChangeLog.Add(
            new ChangeLogEntry
            {
                Action = action,
                Kind = "source_document",
                RecordId = documentId,
                PetId = subjectId,
                Before = JsonSerializer.Serialize(before),
                After = JsonSerializer.Serialize(after),
                Actor = identity.Actor,
                Origin = identity.Origin,
                RequestId = identity.RequestId,
            }
        );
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
