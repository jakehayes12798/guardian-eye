using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using GuardianEye.Core.Import;
using GuardianEye.Core.Tools;

namespace GuardianEye.Tests;

/// <summary>Builds small synthetic audio files with valid headers. The sample data is random so every file has its own hash.</summary>
internal static class SyntheticAudio
{
    /// <summary>A mono 8 kHz 16-bit PCM WAV that lasts the given number of seconds.</summary>
    public static byte[] Wav(int seconds)
    {
        const int byteRate = 16000;
        var data = new byte[seconds * byteRate];
        RandomNumberGenerator.Fill(data);
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write("RIFF"u8);
        w.Write(36 + data.Length);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(8000);
        w.Write(byteRate);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(data.Length);
        w.Write(data);
        return stream.ToArray();
    }

    /// <summary>An MP4 container with one track of the given handler type (<c>soun</c> for audio, <c>vide</c> for video).</summary>
    public static byte[] M4a(int seconds, string handler = "soun", string brand = "M4A ")
    {
        var mvhd = new byte[100];
        BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(12), 1000);
        BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(16), (uint)(seconds * 1000));
        var hdlr = new byte[28];
        Encoding.ASCII.GetBytes(handler).CopyTo(hdlr, 8);
        var payload = new byte[2048];
        RandomNumberGenerator.Fill(payload);
        var ftyp = Concat(Ascii(brand), new byte[4], Ascii("M4A "), Ascii("isom"));
        return Concat(
            Box("ftyp", ftyp),
            Box("moov", Box("mvhd", mvhd), Box("trak", Box("mdia", Box("hdlr", hdlr)))),
            Box("mdat", payload)
        );
    }

    /// <summary>
    /// An MPEG-1 layer III file at 128 kbps and 44.1 kHz with an empty ID3 header. Passing a frame count adds a Xing header to the
    /// first frame, so the duration comes from that count instead of the bitrate.
    /// </summary>
    public static byte[] Mp3(int frames, uint? xingFrames = null)
    {
        const int frameLength = 417;
        var id3 = new byte[] { (byte)'I', (byte)'D', (byte)'3', 4, 0, 0, 0, 0, 0, 0 };
        var body = new byte[frames * frameLength];
        for (var i = 0; i < frames; i++)
        {
            var at = i * frameLength;
            body[at] = 0xFF;
            body[at + 1] = 0xFB;
            body[at + 2] = 0x90;
            body[at + 3] = 0x00;
            RandomNumberGenerator.Fill(body.AsSpan(at + 100, 64));
        }
        if (xingFrames is { } count)
        {
            Ascii("Xing").CopyTo(body, 36);
            body[43] = 1;
            BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(44), count);
        }
        return Concat(id3, body);
    }

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    private static byte[] Box(string type, params byte[][] parts)
    {
        var body = Concat(parts);
        var box = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        Ascii(type).CopyTo(box, 4);
        body.CopyTo(box, 8);
        return box;
    }
}

/// <summary>Checks that audio files are accepted on their content and that their duration is read from the header.</summary>
public sealed class AudioProbeTests
{
    /// <summary>A WAV file's duration is its data size divided by the byte rate in its format chunk.</summary>
    [Fact]
    public void Wav_content_is_accepted_and_its_duration_is_read_from_the_header()
    {
        var result = AudioProbe.Inspect(SyntheticAudio.Wav(3), ".wav");

        Assert.Equal("audio/wav", result.ContentType);
        Assert.Equal(3, result.DurationSeconds);
    }

    /// <summary>An M4A file's duration is read from the movie header, and the extension check ignores case.</summary>
    [Fact]
    public void M4a_content_is_accepted_and_its_duration_is_read_from_the_movie_header()
    {
        var result = AudioProbe.Inspect(SyntheticAudio.M4a(7), ".M4A");

        Assert.Equal("audio/mp4", result.ContentType);
        Assert.Equal(".m4a", result.Extension);
        Assert.Equal(7, result.DurationSeconds);
    }

    /// <summary>Without a Xing header the duration of a constant-bitrate MP3 is estimated from its size and bitrate.</summary>
    [Fact]
    public void Mp3_duration_is_estimated_from_size_and_bitrate_when_there_is_no_frame_count()
    {
        var result = AudioProbe.Inspect(SyntheticAudio.Mp3(100), ".mp3");

        Assert.Equal("audio/mpeg", result.ContentType);
        Assert.Equal(2, result.DurationSeconds);
    }

    /// <summary>A Xing header's frame count is exact, so it wins over the bitrate estimate.</summary>
    [Fact]
    public void Mp3_duration_comes_from_the_frame_count_when_a_xing_header_has_one()
    {
        var result = AudioProbe.Inspect(SyntheticAudio.Mp3(100, xingFrames: 1000), ".mp3");

        Assert.Equal(26, result.DurationSeconds);
    }

    /// <summary>Content that is a real format but not the one the extension claims is refused, naming both.</summary>
    [Fact]
    public void A_file_whose_content_is_another_format_is_refused_and_the_message_names_both()
    {
        var error = Assert.Throws<ToolException>(() =>
            AudioProbe.Inspect(SyntheticAudio.Wav(1), ".m4a")
        );

        Assert.Contains("'.m4a'", error.Message);
        Assert.Contains(".wav", error.Message);
        Assert.Contains("Rename", error.Message);
    }

    /// <summary>Bytes with no audio header are refused whatever the extension says.</summary>
    [Fact]
    public void Content_that_is_not_audio_is_refused_with_the_next_step()
    {
        var error = Assert.Throws<ToolException>(() => AudioProbe.Inspect(new byte[4096], ".mp3"));

        Assert.Contains("not valid MP3, M4A or WAV", error.Message);
        Assert.Contains("renamed", error.Message);
    }

    /// <summary>A lone MPEG sync pattern with no frame after it is not a recording.</summary>
    [Fact]
    public void A_single_mp3_frame_header_is_not_accepted_as_audio()
    {
        var bytes = new byte[417];
        bytes[0] = 0xFF;
        bytes[1] = 0xFB;
        bytes[2] = 0x90;

        Assert.Throws<ToolException>(() => AudioProbe.Inspect(bytes, ".mp3"));
    }

    /// <summary>An MP4 whose track is video is not an audio recording even when it is named .m4a.</summary>
    [Fact]
    public void An_mp4_with_a_video_track_is_refused_even_when_named_m4a()
    {
        Assert.Throws<ToolException>(() =>
            AudioProbe.Inspect(SyntheticAudio.M4a(5, handler: "vide"), ".m4a")
        );
    }

    /// <summary>A WAV that ends before its data chunk has no duration to read and is refused.</summary>
    [Fact]
    public void A_wav_without_a_data_chunk_is_refused()
    {
        var bytes = SyntheticAudio.Wav(1).AsSpan(0, 36).ToArray();

        Assert.Throws<ToolException>(() => AudioProbe.Inspect(bytes, ".wav"));
    }

    /// <summary>An extension outside mp3, m4a and wav is refused before the content is read, listing what is allowed.</summary>
    [Fact]
    public void An_unsupported_extension_is_refused_and_lists_the_allowed_types()
    {
        var error = Assert.Throws<ToolException>(() =>
            AudioProbe.Inspect(SyntheticAudio.Wav(1), ".ogg")
        );

        Assert.Contains(".mp3", error.Message);
        Assert.Contains(".m4a", error.Message);
        Assert.Contains(".wav", error.Message);
    }
}
