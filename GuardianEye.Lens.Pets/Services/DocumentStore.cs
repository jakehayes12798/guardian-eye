using System.Security.Cryptography;
using GuardianEye.Data;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Lens.Pets.Services;

/// <summary>
/// Copies original source documents (vet PDFs, etc.) into a private folder, named by content hash, and records
/// provenance in <c>core.source_document</c>. Re-importing the same file returns the existing record.
/// </summary>
public class DocumentStore(IDbContextFactory<PetsDbContext> dbFactory, string root)
{
    private static readonly Dictionary<string, string> AllowedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".txt"] = "text/plain",
    };

    private const long MaxBytes = 50L * 1024 * 1024;

    public async Task<(SourceDocument Document, bool AlreadyImported)> ImportAsync(
        Guid householdId, Guid? subjectId, string domain, string sourcePath, string? notes)
    {
        var info = new FileInfo(sourcePath);
        if (!info.Exists) throw new FileNotFoundException($"No such file: {sourcePath}");
        if (!AllowedTypes.TryGetValue(info.Extension, out var contentType))
            throw new InvalidOperationException($"Unsupported file type '{info.Extension}'. Allowed: {string.Join(", ", AllowedTypes.Keys)}");
        if (info.Length > MaxBytes) throw new InvalidOperationException("File is larger than 50 MB.");

        string hash;
        await using (var s = info.OpenRead())
            hash = Convert.ToHexString(await SHA256.HashDataAsync(s)).ToLowerInvariant();

        await using var db = await dbFactory.CreateDbContextAsync();
        var existing = await db.SourceDocuments.FirstOrDefaultAsync(d => d.HouseholdId == householdId && d.Sha256 == hash);
        if (existing is not null)
        {
            // Re-importing a file can attach it to a pet it was not linked to before (never re-assigns it to a different one).
            if (existing.SubjectId is null && subjectId is not null)
            {
                existing.SubjectId = subjectId;
                await db.SaveChangesAsync();
            }
            return (existing, true);
        }

        var relative = Path.Combine(domain, hash[..2], hash + info.Extension.ToLowerInvariant());
        var destination = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(info.FullName, destination, overwrite: false);

        var doc = new SourceDocument
        {
            HouseholdId = householdId,
            SubjectId = subjectId,
            Domain = domain,
            FileName = info.Name,
            ContentType = contentType,
            Sha256 = hash,
            SizeBytes = info.Length,
            StoragePath = relative.Replace('\\', '/'),
            Notes = notes,
        };
        db.SourceDocuments.Add(doc);
        await db.SaveChangesAsync();
        return (doc, false);
    }
}
