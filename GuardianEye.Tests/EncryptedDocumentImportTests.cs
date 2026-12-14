using System.Security.Cryptography;
using System.Text;
using GuardianEye.Core.Import;
using GuardianEye.Data;
using GuardianEye.Lens.Health;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using GuardianEye.Lens.Pets;
using GuardianEye.Lens.Pets.Services;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Tests;

[Collection("db")]
public class EncryptedDocumentImportTests(DbFixture fixture)
{
    [DbFact]
    public async Task PetsImportRetainsEncryptedBytesAndProtectsDuplicateInputs()
    {
        var files = new DocumentFiles(RandomNumberGenerator.GetBytes(32));
        var store = new DocumentStore(
            fixture.Get<IDbContextFactory<PetsDbContext>>(),
            fixture.DocumentRoot,
            files
        );
        await ExerciseLifecycleAsync(
            files,
            async file =>
                (await store.ImportAsync(fixture.HouseholdId, null, "pets", file, null)).Document
        );
    }

    [DbFact]
    public async Task HealthImportRetainsEncryptedBytesAndProtectsDuplicateInputs()
    {
        var files = new DocumentFiles(RandomNumberGenerator.GetBytes(32));
        var person = fixture.NewPerson();
        await using var db = fixture.Health();
        var provider = new Provider
        {
            HouseholdId = fixture.HouseholdId,
            Name = $"Synthetic {Guid.NewGuid():N}",
            DefaultSensitivity = Sensitivity.Standard,
        };
        db.Providers.Add(provider);
        await db.SaveChangesAsync();
        var importer = new HealthImporter(
            fixture.Get<IDbContextFactory<HealthDbContext>>(),
            fixture.Get<IDbContextFactory<CoreDbContext>>(),
            fixture.DocumentRoot,
            files
        );
        await ExerciseLifecycleAsync(
            files,
            async file =>
            {
                var result = await importer.ImportAsync(
                    fixture.HouseholdId,
                    person.Id,
                    provider,
                    Sensitivity.Standard,
                    file,
                    null
                );
                return await db
                    .SourceDocuments.AsNoTracking()
                    .SingleAsync(d => d.Id == result.DocumentId);
            }
        );
    }

    private async Task ExerciseLifecycleAsync(
        DocumentFiles files,
        Func<string, Task<SourceDocument>> import
    )
    {
        var contents = Encoding.UTF8.GetBytes($"Synthetic document {Guid.NewGuid():N}");
        var name = $"synthetic-{Guid.NewGuid():N}.txt";
        var pending = Path.Combine(fixture.DocumentRoot, "Pending", name);
        await File.WriteAllBytesAsync(pending, contents);
        var first = await import(name);
        var retained = DocumentFiles.ResolveStoredPath(fixture.DocumentRoot, first.StoragePath);
        Assert.False(File.Exists(pending));
        var encrypted = await File.ReadAllBytesAsync(retained);
        Assert.False(contents.AsSpan().SequenceEqual(encrypted));
        Assert.Equal(contents, await files.ReadAsync(retained, first.Sha256));

        // A missing retained file is re-created before the matching source is removed.
        File.Delete(retained);
        await File.WriteAllBytesAsync(pending, contents);
        Assert.Equal(first.Id, (await import(name)).Id);
        Assert.False(File.Exists(pending));
        Assert.Equal(contents, await files.ReadAsync(retained, first.Sha256));

        var corrupted = new byte[] { 1, 2, 3 };
        await File.WriteAllBytesAsync(retained, corrupted);
        await File.WriteAllBytesAsync(pending, contents);
        try
        {
            await Assert.ThrowsAsync<DocumentFileException>(() => import(name));
            Assert.Equal(contents, await File.ReadAllBytesAsync(pending));
            Assert.Equal(corrupted, await File.ReadAllBytesAsync(retained));
        }
        finally
        {
            File.Delete(pending);
        }
    }
}
