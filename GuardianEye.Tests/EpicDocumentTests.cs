using System.Net;
using System.Text;
using System.Text.Json;
using GuardianEye.Lens.Health.Services;
using Xunit;

namespace GuardianEye.Tests;

public class EpicDocumentTests
{
    private sealed class Stub(Func<Uri, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<Uri> Requested { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        { Requested.Add(request.RequestUri!); return Task.FromResult(reply(request.RequestUri!)); }
    }

    private static JsonElement DocRef(string type, string url) => JsonDocument.Parse(
        "{\"resourceType\":\"DocumentReference\",\"id\":\"d\",\"content\":[{\"attachment\":{\"contentType\":\"" + type + "\",\"url\":\"" + url + "\"}}]}").RootElement.Clone();

    private static HttpResponseMessage Xml(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/xml") };

    private const string Base = "https://fhir.example.org/api/FHIR/R4";

    [Fact]
    public async Task A_cda_binary_is_downloaded_and_html_notes_and_foreign_hosts_are_not()
    {
        var stub = new Stub(u => u.AbsolutePath.EndsWith("/Binary/cda1") ? Xml("<ClinicalDocument xmlns=\"urn:hl7-org:v3\"/>") : new HttpResponseMessage(HttpStatusCode.NotFound));
        var notes = new List<string>();
        var docs = await EpicSync.DownloadDocumentsAsync(new HttpClient(stub), Base, new Uri(Base), "tok",
            [DocRef("application/xml", "Binary/cda1"), DocRef("text/html", "Binary/note1"), DocRef("application/xml", "https://evil.example.com/Binary/x")], notes, CancellationToken.None);
        Assert.Single(docs);
        Assert.Equal([new Uri(Base + "/Binary/cda1")], stub.Requested);
        Assert.Empty(notes);
    }

    [Fact]
    public async Task An_xml_attachment_that_is_not_a_clinical_document_is_skipped_with_a_note()
    {
        var stub = new Stub(_ => Xml("<html/>"));
        var notes = new List<string>();
        var docs = await EpicSync.DownloadDocumentsAsync(new HttpClient(stub), Base, new Uri(Base), "tok", [DocRef("text/xml", "Binary/a")], notes, CancellationToken.None);
        Assert.Empty(docs);
        Assert.Contains(notes, n => n.Contains("not a C-CDA"));
    }

    [Fact]
    public async Task A_failed_download_is_noted_and_does_not_stop_the_others()
    {
        var stub = new Stub(u => u.AbsolutePath.EndsWith("/a") ? new HttpResponseMessage(HttpStatusCode.Forbidden) : Xml("<ClinicalDocument xmlns=\"urn:hl7-org:v3\"/>"));
        var notes = new List<string>();
        var docs = await EpicSync.DownloadDocumentsAsync(new HttpClient(stub), Base, new Uri(Base), "tok", [DocRef("application/xml", "Binary/a"), DocRef("application/xml", "Binary/b")], notes, CancellationToken.None);
        Assert.Single(docs);
        Assert.Contains(notes, n => n.Contains("HTTP 403"));
    }
}
