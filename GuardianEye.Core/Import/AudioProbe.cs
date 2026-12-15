using System.Buffers.Binary;
using GuardianEye.Core.Tools;

namespace GuardianEye.Core.Import;

/// <summary>
/// Checks that an audio file really is what its extension claims and reads its duration from the file header. Only MP3, M4A and
/// WAV are accepted and nothing is decoded or transcoded, so the probe reads a few header fields and never the audio samples.
/// </summary>
public static class AudioProbe
{
    /// <summary>The file extensions the probe accepts, with the content type recorded for each.</summary>
    public static readonly IReadOnlyDictionary<string, string> AllowedTypes = new Dictionary<
        string,
        string
    >(StringComparer.OrdinalIgnoreCase)
    {
        [".mp3"] = "audio/mpeg",
        [".m4a"] = "audio/mp4",
        [".wav"] = "audio/wav",
    };

    /// <summary>What the probe learned about an accepted file.</summary>
    /// <param name="ContentType">The content type for the detected format.</param>
    /// <param name="Extension">The lower-case extension, including the dot.</param>
    /// <param name="DurationSeconds">The duration in whole seconds, or null when the header does not state one.</param>
    public sealed record Result(string ContentType, string Extension, int? DurationSeconds);

    private static readonly string[] Mp4AudioBrands =
    [
        "M4A ",
        "M4B ",
        "isom",
        "iso2",
        "mp41",
        "mp42",
    ];

    /// <summary>Verifies the content of an audio file and reads its duration.</summary>
    /// <param name="bytes">The whole file.</param>
    /// <param name="extension">The file's extension, including the dot.</param>
    /// <returns>The detected content type and duration.</returns>
    /// <exception cref="ToolException">The extension is not supported, the content is not audio, or it is a different format from the extension.</exception>
    public static Result Inspect(ReadOnlySpan<byte> bytes, string extension)
    {
        var ext = extension.ToLowerInvariant();
        if (!AllowedTypes.TryGetValue(ext, out var contentType))
            throw new ToolException(
                $"Unsupported audio type '{extension}'. Allowed: {string.Join(", ", AllowedTypes.Keys)}. Export the recording as one of these formats and try again."
            );

        var detected = Detect(bytes);
        if (detected is null)
            throw new ToolException(
                $"The file is named '{ext}' but its content is not valid MP3, M4A or WAV audio, so nothing was imported. Check that the file is a complete recording and was not renamed from another format."
            );
        if (detected != ext)
            throw new ToolException(
                $"The file is named '{ext}' but its content is {detected} audio, so nothing was imported. Rename it to '{detected}' or re-export it."
            );

        return new Result(
            contentType,
            ext,
            detected switch
            {
                ".wav" => WavSeconds(bytes),
                ".m4a" => Mp4Seconds(bytes),
                _ => Mp3Seconds(bytes),
            }
        );
    }

    private static string? Detect(ReadOnlySpan<byte> b)
    {
        if (
            b.Length >= 12
            && b[..4].SequenceEqual("RIFF"u8)
            && b.Slice(8, 4).SequenceEqual("WAVE"u8)
        )
            return WavSeconds(b) is not null ? ".wav" : null;
        if (b.Length >= 12 && b.Slice(4, 4).SequenceEqual("ftyp"u8))
            return IsMp4Audio(b) ? ".m4a" : null;
        return Mp3Start(b) is not null ? ".mp3" : null;
    }

    private static int? WavSeconds(ReadOnlySpan<byte> b)
    {
        uint byteRate = 0;
        long dataBytes = -1;
        var pos = 12;
        while (pos + 8 <= b.Length)
        {
            var id = b.Slice(pos, 4);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(pos + 4, 4));
            var body = pos + 8;
            if (id.SequenceEqual("fmt "u8) && size >= 16 && body + 16 <= b.Length)
                byteRate = BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(body + 8, 4));
            else if (id.SequenceEqual("data"u8))
            {
                dataBytes = Math.Min(size, b.Length - body);
                break;
            }
            pos = (int)Math.Min(int.MaxValue, body + size + (size & 1));
        }
        if (byteRate == 0 || dataBytes < 0)
            return null;
        return (int)(dataBytes / byteRate);
    }

    private static int? Mp4Seconds(ReadOnlySpan<byte> b)
    {
        var moov = FindBox(b, 0, b.Length, "moov"u8);
        if (moov is null)
            return null;
        var mvhd = FindBox(b, moov.Value.Body, moov.Value.End, "mvhd"u8);
        if (mvhd is null || mvhd.Value.End - mvhd.Value.Body < 20)
            return null;
        var p = mvhd.Value.Body;
        var version = b[p];
        uint timescale;
        ulong duration;
        if (version == 1 && mvhd.Value.End - p >= 32)
        {
            timescale = BinaryPrimitives.ReadUInt32BigEndian(b.Slice(p + 20, 4));
            duration = BinaryPrimitives.ReadUInt64BigEndian(b.Slice(p + 24, 8));
        }
        else
        {
            timescale = BinaryPrimitives.ReadUInt32BigEndian(b.Slice(p + 12, 4));
            duration = BinaryPrimitives.ReadUInt32BigEndian(b.Slice(p + 16, 4));
        }
        return timescale == 0 ? null : (int)Math.Min(int.MaxValue, duration / timescale);
    }

    /// <summary>An MP4 container counts as audio only when it names an audio brand and has a sound track and no video track.</summary>
    private static bool IsMp4Audio(ReadOnlySpan<byte> b)
    {
        var brand = System.Text.Encoding.ASCII.GetString(b.Slice(8, 4));
        if (!Mp4AudioBrands.Contains(brand))
            return false;
        var moov = FindBox(b, 0, b.Length, "moov"u8);
        if (moov is null)
            return false;
        var sound = false;
        var pos = moov.Value.Body;
        while (FindBox(b, pos, moov.Value.End, "trak"u8) is { } trak)
        {
            var mdia = FindBox(b, trak.Body, trak.End, "mdia"u8);
            var hdlr = mdia is null ? null : FindBox(b, mdia.Value.Body, mdia.Value.End, "hdlr"u8);
            if (hdlr is { } h && h.End - h.Body >= 12)
            {
                var handler = b.Slice(h.Body + 8, 4);
                if (handler.SequenceEqual("vide"u8))
                    return false;
                if (handler.SequenceEqual("soun"u8))
                    sound = true;
            }
            pos = trak.End;
        }
        return sound;
    }

    private readonly record struct Box(int Body, int End);

    /// <summary>Finds the first box of a type among the sibling boxes in a byte range.</summary>
    private static Box? FindBox(ReadOnlySpan<byte> b, int start, int end, ReadOnlySpan<byte> type)
    {
        var pos = start;
        while (pos + 8 <= end)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(b.Slice(pos, 4));
            var header = 8;
            if (size == 1 && pos + 16 <= end)
            {
                size = (long)
                    Math.Min(
                        BinaryPrimitives.ReadUInt64BigEndian(b.Slice(pos + 8, 8)),
                        int.MaxValue
                    );
                header = 16;
            }
            else if (size == 0)
                size = end - pos;
            if (size < header || pos + size > end)
                return null;
            if (b.Slice(pos + 4, 4).SequenceEqual(type))
                return new Box(pos + header, (int)(pos + size));
            pos += (int)size;
        }
        return null;
    }

    private static int? Mp3Seconds(ReadOnlySpan<byte> b)
    {
        var frame = Mp3Start(b);
        if (frame is null)
            return null;
        var (start, header) = frame.Value;
        var sideInfo = header.Version == 3 ? (header.Mono ? 17 : 32) : (header.Mono ? 9 : 17);
        var xing = start + 4 + (header.Crc ? 2 : 0) + sideInfo;
        if (
            xing + 12 <= b.Length
            && (
                b.Slice(xing, 4).SequenceEqual("Xing"u8) || b.Slice(xing, 4).SequenceEqual("Info"u8)
            )
            && (b[xing + 7] & 1) != 0
        )
        {
            var frames = BinaryPrimitives.ReadUInt32BigEndian(b.Slice(xing + 8, 4));
            return (int)(frames * (long)header.SamplesPerFrame / header.SampleRate);
        }
        return (int)((b.Length - start) * 8L / header.BitRate);
    }

    private readonly record struct Mp3Header(
        int Version,
        bool Mono,
        bool Crc,
        int BitRate,
        int SampleRate,
        int SamplesPerFrame,
        int FrameLength
    );

    /// <summary>Finds the first MPEG layer III frame after any ID3 tag and requires a second frame right after it, so a lone sync pattern is not accepted.</summary>
    private static (int Start, Mp3Header Header)? Mp3Start(ReadOnlySpan<byte> b)
    {
        var pos = 0;
        if (b.Length >= 10 && b[..3].SequenceEqual("ID3"u8))
        {
            var size = (b[6] << 21) | (b[7] << 14) | (b[8] << 7) | b[9];
            pos = 10 + size + ((b[5] & 0x10) != 0 ? 10 : 0);
        }
        var limit = Math.Min(b.Length - 4, pos + 65536);
        for (; pos <= limit; pos++)
        {
            if (b[pos] != 0xFF || (b[pos + 1] & 0xE0) != 0xE0)
                continue;
            if (ReadMp3Header(b.Slice(pos, 4)) is not { } header)
                continue;
            var next = pos + header.FrameLength;
            if (next + 2 > b.Length || b[next] != 0xFF || (b[next + 1] & 0xE0) != 0xE0)
                continue;
            return (pos, header);
        }
        return null;
    }

    private static Mp3Header? ReadMp3Header(ReadOnlySpan<byte> h)
    {
        var versionBits = (h[1] >> 3) & 3;
        var layer = (h[1] >> 1) & 3;
        if (versionBits == 1 || layer != 1)
            return null;
        var bitrateIndex = h[2] >> 4;
        var rateIndex = (h[2] >> 2) & 3;
        if (bitrateIndex is 0 or 15 || rateIndex == 3)
            return null;
        var mpeg1 = versionBits == 3;
        int[] mpeg1Rates = [44100, 48000, 32000];
        var sampleRate =
            mpeg1Rates[rateIndex]
            >> (
                versionBits == 2 ? 1
                : versionBits == 0 ? 2
                : 0
            );
        int[] mpeg1Bitrates = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
        int[] mpeg2Bitrates = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
        var bitRate = (mpeg1 ? mpeg1Bitrates : mpeg2Bitrates)[bitrateIndex] * 1000;
        var samples = mpeg1 ? 1152 : 576;
        var padding = (h[2] >> 1) & 1;
        var frameLength = (mpeg1 ? 144 : 72) * bitRate / sampleRate + padding;
        return new Mp3Header(
            mpeg1 ? 3 : 2,
            (h[3] >> 6) == 3,
            (h[1] & 1) == 0,
            bitRate,
            sampleRate,
            samples,
            frameLength
        );
    }
}
