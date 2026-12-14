using System.Net;
using System.Text;
using System.Text.Json;
using GuardianEye.Lens.Health.Services;
using Xunit;

namespace GuardianEye.Tests;

public class SmartFhirDocumentTests
{
    private sealed class Stub(Func<Uri, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<Uri> Requested { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            Requested.Add(request.RequestUri!);
            return Task.FromResult(reply(request.RequestUri!));
        }
    }

    private static JsonElement DocRef(string type, string url) =>
        JsonDocument
            .Parse(
                "{\"resourceType\":\"DocumentReference\",\"id\":\"d\",\"content\":[{\"attachment\":{\"contentType\":\""
                    + type
                    + "\",\"url\":\""
                    + url
                    + "\"}}]}"
            )
            .RootElement.Clone();

    private static HttpResponseMessage Xml(string body) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/xml"),
        };

    private const string Base = "https://fhir.example.org/api/FHIR/R4";

    [Fact]
    public async Task A_cda_binary_is_downloaded_and_html_notes_and_foreign_hosts_are_not()
    {
        var stub = new Stub(u =>
            u.AbsolutePath.EndsWith("/Binary/cda1")
                ? Xml("<ClinicalDocument xmlns=\"urn:hl7-org:v3\"/>")
                : new HttpResponseMessage(HttpStatusCode.NotFound)
        );
        var notes = new List<string>();
        var docs = await SmartFhirSync.DownloadDocumentsAsync(
            new HttpClient(stub),
            Base,
            new Uri(Base),
            "tok",
            [
                DocRef("application/xml", "Binary/cda1"),
                DocRef("text/html", "Binary/note1"),
                DocRef("application/xml", "https://evil.example.com/Binary/x"),
            ],
            notes,
            CancellationToken.None
        );
        Assert.Single(docs);
        Assert.Equal([new Uri(Base + "/Binary/cda1")], stub.Requested);
        Assert.Empty(notes);
    }

    [Fact]
    public async Task An_xml_attachment_that_is_not_a_clinical_document_is_skipped_with_a_note()
    {
        var stub = new Stub(_ => Xml("<html/>"));
        var notes = new List<string>();
        var docs = await SmartFhirSync.DownloadDocumentsAsync(
            new HttpClient(stub),
            Base,
            new Uri(Base),
            "tok",
            [DocRef("text/xml", "Binary/a")],
            notes,
            CancellationToken.None
        );
        Assert.Empty(docs);
        Assert.Contains(notes, n => n.Contains("not a C-CDA"));
    }

    [Fact]
    public async Task A_failed_download_is_noted_and_does_not_stop_the_others()
    {
        var stub = new Stub(u =>
            u.AbsolutePath.EndsWith("/a")
                ? new HttpResponseMessage(HttpStatusCode.Forbidden)
                : Xml("<ClinicalDocument xmlns=\"urn:hl7-org:v3\"/>")
        );
        var notes = new List<string>();
        var docs = await SmartFhirSync.DownloadDocumentsAsync(
            new HttpClient(stub),
            Base,
            new Uri(Base),
            "tok",
            [DocRef("application/xml", "Binary/a"), DocRef("application/xml", "Binary/b")],
            notes,
            CancellationToken.None
        );
        Assert.Single(docs);
        Assert.Contains(notes, n => n.Contains("HTTP 403"));
    }

    private static JsonElement DatedDocRef(string date, string url) =>
        JsonDocument
            .Parse(
                "{\"resourceType\":\"DocumentReference\",\"id\":\"d\",\"date\":\""
                    + date
                    + "\",\"content\":[{\"attachment\":{\"contentType\":\"application/xml\",\"url\":\""
                    + url
                    + "\"}}]}"
            )
            .RootElement.Clone();

    [Fact]
    public async Task A_root_relative_link_resolves_against_the_host_without_repeating_the_endpoint_path()
    {
        var stub = new Stub(_ => Xml("<ClinicalDocument xmlns=\"urn:hl7-org:v3\"/>"));
        var docs = await SmartFhirSync.DownloadDocumentsAsync(
            new HttpClient(stub),
            Base,
            new Uri(Base),
            "tok",
            [DocRef("application/xml", "/api/FHIR/R4/Binary/cda1")],
            [],
            CancellationToken.None
        );
        Assert.Single(docs);
        Assert.Equal([new Uri(Base + "/Binary/cda1")], stub.Requested);
    }

    [Fact]
    public async Task Documents_come_back_oldest_first_whatever_order_the_server_listed_them()
    {
        var stub = new Stub(u =>
            Xml(
                "<ClinicalDocument xmlns=\"urn:hl7-org:v3\"><id root=\""
                    + u.AbsolutePath.Split('/').Last()
                    + "\"/></ClinicalDocument>"
            )
        );
        var docs = await SmartFhirSync.DownloadDocumentsAsync(
            new HttpClient(stub),
            Base,
            new Uri(Base),
            "tok",
            [
                DatedDocRef("2024-05-01T00:00:00Z", "Binary/new"),
                DatedDocRef("2023-01-01T00:00:00Z", "Binary/old"),
            ],
            [],
            CancellationToken.None
        );
        Assert.Equal(2, docs.Count);
        Assert.Contains("old", Encoding.UTF8.GetString(docs[0].Bytes));
        Assert.Contains("new", Encoding.UTF8.GetString(docs[1].Bytes));
    }

    private sealed class ChunkedBody(int length) : HttpContent
    {
        protected override Task SerializeToStreamAsync(
            Stream stream,
            System.Net.TransportContext? context
        ) => stream.WriteAsync(new byte[length]).AsTask();

        protected override bool TryComputeLength(out long l)
        {
            l = 0;
            return false;
        }
    }

    [Fact]
    public async Task An_oversized_response_without_a_length_header_is_refused()
    {
        var stub = new Stub(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ChunkedBody(11 * 1024 * 1024),
        });
        var notes = new List<string>();
        var docs = await SmartFhirSync.DownloadDocumentsAsync(
            new HttpClient(stub),
            Base,
            new Uri(Base),
            "tok",
            [DocRef("application/xml", "Binary/big")],
            notes,
            CancellationToken.None
        );
        Assert.Empty(docs);
        Assert.Contains(notes, n => n.Contains("too large"));
    }

    private sealed class StalledStream : Stream
    {
        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken ct = default
        )
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => 0;
            set => throw new NotSupportedException();
        }

        public override void Flush() { }

        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();

        public override void SetLength(long v) => throw new NotSupportedException();

        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_stalled_body_times_out_and_is_skipped_while_the_next_document_still_downloads()
    {
        var stub = new Stub(u =>
            u.AbsolutePath.EndsWith("/slow")
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new StalledStream()),
                }
                : Xml("<ClinicalDocument xmlns=\"urn:hl7-org:v3\"/>")
        );
        var notes = new List<string>();
        var docs = await SmartFhirSync.DownloadDocumentsAsync(
            new HttpClient(stub),
            Base,
            new Uri(Base),
            "tok",
            [DocRef("application/xml", "Binary/slow"), DocRef("application/xml", "Binary/ok")],
            notes,
            CancellationToken.None,
            TimeSpan.FromMilliseconds(200)
        );
        Assert.Single(docs);
        Assert.Contains(notes, n => n.Contains("timed out"));
    }

    [Fact]
    public async Task Caller_cancellation_is_not_swallowed()
    {
        var stub = new Stub(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StalledStream()),
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SmartFhirSync.DownloadDocumentsAsync(
                new HttpClient(stub),
                Base,
                new Uri(Base),
                "tok",
                [DocRef("application/xml", "Binary/slow")],
                [],
                cts.Token
            )
        );
    }

    private sealed class BrokenStream : Stream
    {
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken ct = default
        ) => throw new IOException("connection reset");

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new IOException("connection reset");

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => 0;
            set => throw new NotSupportedException();
        }

        public override void Flush() { }

        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();

        public override void SetLength(long v) => throw new NotSupportedException();

        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_connection_that_breaks_mid_body_skips_that_document_and_keeps_the_rest()
    {
        var stub = new Stub(u =>
            u.AbsolutePath.EndsWith("/bad")
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new BrokenStream()),
                }
                : Xml("<ClinicalDocument xmlns=\"urn:hl7-org:v3\"/>")
        );
        var notes = new List<string>();
        var docs = await SmartFhirSync.DownloadDocumentsAsync(
            new HttpClient(stub),
            Base,
            new Uri(Base),
            "tok",
            [DocRef("application/xml", "Binary/bad"), DocRef("application/xml", "Binary/ok")],
            notes,
            CancellationToken.None
        );
        Assert.Single(docs);
        Assert.Contains(notes, n => n.Contains("connection failed"));
    }
}
