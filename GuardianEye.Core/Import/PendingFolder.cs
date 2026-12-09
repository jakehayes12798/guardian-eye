using System.Security.Cryptography;

namespace GuardianEye.Core.Import;

/// <summary>
/// The import sandbox shared by Lenses: a file is read only if it is a plain file directly inside
/// the Pending folder (no paths, links or oversized files), read once so its hash and stored copy describe
/// identical bytes, and moved to the Processed folder after the Lens has recorded it.
/// </summary>
public static class PendingFolder
{
    public const long MaxBytes = 50L * 1024 * 1024;

    public sealed record Pending(
        string FileName,
        string Extension,
        string ContentType,
        byte[] Bytes,
        string Sha256,
        string SourcePath,
        string ProcessedRoot
    );

    public static async Task<Pending> ReadAsync(
        string root,
        string fileName,
        IReadOnlyDictionary<string, string> allowedTypes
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
        if (!allowedTypes.TryGetValue(info.Extension, out var contentType))
            throw new InvalidOperationException(
                $"Unsupported file type '{info.Extension}'. Allowed: {string.Join(", ", allowedTypes.Keys)}"
            );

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

        return new Pending(
            info.Name,
            info.Extension.ToLowerInvariant(),
            contentType,
            bytes,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            sourcePath,
            processedRoot
        );
    }

    public static void MoveToProcessed(Pending file)
    {
        var destination = Path.Combine(
            file.ProcessedRoot,
            $"{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}-{file.FileName}"
        );
        File.Move(file.SourcePath, destination);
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
}
