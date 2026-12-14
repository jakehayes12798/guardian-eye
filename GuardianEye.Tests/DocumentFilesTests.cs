using System.Security.Cryptography;
using System.Text;
using GuardianEye.Core.Import;

namespace GuardianEye.Tests;

public class DocumentFilesTests
{
    [Fact]
    public async Task UpgradesLegacyPayloadAndRejectsWrongKeyAndTampering()
    {
        var path = Path.GetTempFileName();
        try
        {
            var contents = Encoding.UTF8.GetBytes("Synthetic document");
            var hash = Convert.ToHexString(SHA256.HashData(contents));
            var store = new DocumentFiles(RandomNumberGenerator.GetBytes(32));
            await File.WriteAllBytesAsync(path, contents);
            Assert.Equal(contents, await store.ReadAsync(path, hash));
            await store.UpgradeAsync(path, hash);
            var encrypted = await File.ReadAllBytesAsync(path);
            Assert.False(contents.AsSpan().SequenceEqual(encrypted));
            await store.UpgradeAsync(path, hash);
            Assert.Equal(encrypted, await File.ReadAllBytesAsync(path));
            Assert.Equal(contents, await store.ReadAsync(path, hash));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new DocumentFiles().ReadAsync(path, hash)
            );
            await Assert.ThrowsAsync<DocumentFileException>(() =>
                new DocumentFiles(RandomNumberGenerator.GetBytes(32)).ReadAsync(path, hash)
            );
            encrypted[^1] ^= 1;
            await File.WriteAllBytesAsync(path, encrypted);
            await Assert.ThrowsAsync<DocumentFileException>(() => store.ReadAsync(path, hash));
            await Assert.ThrowsAsync<DocumentFileException>(() =>
                store.WriteAsync(path, contents, hash)
            );
            Assert.Equal(encrypted, await File.ReadAllBytesAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
