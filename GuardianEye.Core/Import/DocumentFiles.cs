using System.Security.Cryptography;
using GuardianEye.Core.Configuration;
using GuardianEye.Core.Tools;
using Microsoft.Extensions.Configuration;

namespace GuardianEye.Core.Import;

/// <summary>Reads and writes content-addressed document payloads, with optional authenticated encryption.</summary>
public sealed class DocumentFiles
{
    private const string SecretId = "GuardianEye:Documents:EncryptionKeySecretId";
    private const string Token = "GuardianEye:Documents:BwsAccessToken";
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static ReadOnlySpan<byte> Magic => "GuardianEyeDocument\x01"u8;
    private readonly byte[]? _key;

    /// <summary>Creates the document codec, passing a 32-byte key to enable encryption.</summary>
    public DocumentFiles(byte[]? key = null)
    {
        if (key is not null && key.Length != 32)
            throw new ArgumentException(
                "Document encryption requires exactly 32 key bytes. Check the Bitwarden document key.",
                nameof(key)
            );
        _key = key?.ToArray();
    }

    /// <summary>Whether configured writes require encryption.</summary>
    public bool EncryptionEnabled => _key is not null;

    /// <summary>Loads the encryption key through the configured Bitwarden secret reference.</summary>
    public static DocumentFiles FromConfiguration(IConfiguration configuration)
    {
        var secretId = configuration[SecretId];
        if (string.IsNullOrWhiteSpace(secretId))
            return new();
        if (configuration[Token] is { Length: > 0 } accessToken)
            Environment.SetEnvironmentVariable("BWS_ACCESS_TOKEN", accessToken);

        var encoded = new ConfigurationBuilder()
            .AddSecretsManager([new SecretMapping(secretId, "Key")])
            .Build()["Key"];
        Span<byte> key = stackalloc byte[32];
        try
        {
            if (
                encoded is null
                || !Convert.TryFromBase64String(encoded, key, out var count)
                || count != key.Length
            )
                throw new InvalidOperationException(
                    $"Could not load a 32-byte base64 document encryption key from {SecretId}. Check BWS access and the referenced secret, then restart."
                );
            return new DocumentFiles(key.ToArray());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>Resolves database document storage paths within the configured store root.</summary>
    public static string ResolveStoredPath(string root, string relativePath)
    {
        var fullRoot = Path.GetFullPath(root);
        if (
            Path.IsPathRooted(relativePath)
            || string.IsNullOrWhiteSpace(relativePath)
            || relativePath
                .Split('/', '\\')
                .Any(part => part is ".." or "." or "" || part.Contains(':'))
        )
            throw new DocumentFileException(
                "The document storage path is invalid. Check its database reference and recover the original path before retrying."
            );
        return Path.GetFullPath(relativePath, fullRoot);
    }

    /// <summary>Reads a document and verifies its plaintext against the expected SHA-256 digest.</summary>
    public async Task<byte[]> ReadAsync(string path, string expectedHash)
    {
        RejectLink(path);
        return Decode(await File.ReadAllBytesAsync(path), expectedHash);
    }

    /// <summary>Stores a document without overwriting an existing verified payload.</summary>
    public async Task WriteAsync(string path, byte[] contents, string expectedHash)
    {
        if (File.Exists(path))
        {
            await ReadAsync(path, expectedHash);
            return;
        }
        try
        {
            await PublishAsync(path, Encode(contents, expectedHash), overwrite: false);
        }
        catch (IOException) when (File.Exists(path))
        {
            await ReadAsync(path, expectedHash);
        }
    }

    /// <summary>Upgrades a verified plaintext payload in place while application writers are stopped.</summary>
    public async Task UpgradeAsync(string path, string expectedHash)
    {
        if (!EncryptionEnabled)
            throw new InvalidOperationException(
                $"Configure {SecretId} before upgrading the document store."
            );
        RejectLink(path);
        var payload = await File.ReadAllBytesAsync(path);
        var contents = Decode(payload, expectedHash);
        if (HasHash(payload, expectedHash))
            await PublishAsync(path, Encode(contents, expectedHash), overwrite: true);
    }

    /// <summary>Verifies a duplicate's retained payload or restores a missing copy from the new input.</summary>
    public async Task VerifyOrRestoreAsync(
        string root,
        string relativePath,
        byte[] contents,
        string expectedHash
    )
    {
        var path = ResolveStoredPath(root, relativePath);
        RejectLink(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await WriteAsync(path, contents, expectedHash);
    }

    private byte[] Encode(byte[] contents, string expectedHash)
    {
        if (!HasHash(contents, expectedHash))
            throw new DocumentFileException(
                "The document bytes do not match their expected SHA-256. Check the source file and retry."
            );
        if (_key is null)
            return contents;
        var header = Magic.Length + NonceSize + TagSize;
        var payload = new byte[header + contents.Length];
        Magic.CopyTo(payload);
        var nonce = payload.AsSpan(Magic.Length, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var cipher = new AesGcm(_key, TagSize);
        cipher.Encrypt(
            nonce,
            contents,
            payload.AsSpan(header),
            payload.AsSpan(Magic.Length + NonceSize, TagSize),
            Convert.FromHexString(expectedHash)
        );
        return payload;
    }

    private byte[] Decode(byte[] payload, string expectedHash)
    {
        if (HasHash(payload, expectedHash))
            return payload;
        var header = Magic.Length + NonceSize + TagSize;
        if (!payload.AsSpan().StartsWith(Magic) || payload.Length < header)
            throw new DocumentFileException(
                "The stored document digest does not match. Check the document store or recover it from backup."
            );
        if (_key is null)
            throw new InvalidOperationException(
                $"The stored document is encrypted. Restore access to the key configured by {SecretId}."
            );
        var plaintext = new byte[payload.Length - header];
        try
        {
            using var cipher = new AesGcm(_key, TagSize);
            cipher.Decrypt(
                payload.AsSpan(Magic.Length, NonceSize),
                payload.AsSpan(header),
                payload.AsSpan(Magic.Length + NonceSize, TagSize),
                plaintext,
                Convert.FromHexString(expectedHash)
            );
            if (!HasHash(plaintext, expectedHash))
                throw new DocumentFileException(
                    "The decrypted document digest does not match its database reference. Recover the original file from backup."
                );
            return plaintext;
        }
        catch (AuthenticationTagMismatchException ex)
        {
            throw new DocumentFileException(
                "The stored document failed authentication. Check that the original encryption key is configured or recover the file from backup.",
                ex
            );
        }
    }

    private static bool HasHash(byte[] bytes, string expectedHash) =>
        string.Equals(
            Convert.ToHexString(SHA256.HashData(bytes)),
            expectedHash,
            StringComparison.OrdinalIgnoreCase
        );

    private static void RejectLink(string path)
    {
        for (
            FileSystemInfo? entry = new FileInfo(path);
            entry is not null;
            entry = entry switch
                {
                    FileInfo file => file.Directory,
                    DirectoryInfo directory => directory.Parent,
                    _ => null,
                }
        )
        {
            if (
                entry.LinkTarget is not null
                || (entry.Exists && entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            )
                throw new DocumentFileException(
                    "The document path contains a symbolic link or reparse point. Use an ordinary document store folder."
                );
        }
    }

    private static async Task PublishAsync(string path, byte[] payload, bool overwrite)
    {
        RejectLink(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (
                var stream = new FileStream(
                    temporary,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    81920,
                    true
                )
            )
            {
                await stream.WriteAsync(payload);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

/// <summary>A document-store failure with an operator-safe cause and remediation message.</summary>
public sealed class DocumentFileException(string message, Exception? innerException = null)
    : IOException(message, innerException),
        ICallerFacingException;
