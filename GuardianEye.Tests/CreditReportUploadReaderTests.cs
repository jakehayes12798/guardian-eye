using System.Text;
using GuardianEye.Gateway;
using GuardianEye.Lens.Finance.Services;
using Microsoft.AspNetCore.Http;

namespace GuardianEye.Tests;

/// <summary>Tests the HTTP multipart trust boundary for credit-report uploads.</summary>
public sealed class CreditReportUploadReaderTests
{
    private const string Boundary = "guardian-eye-test-boundary";

    /// <summary>Rejects a request whose media type is not multipart form data.</summary>
    [Fact]
    public async Task Rejects_non_multipart_content_type_with_next_step()
    {
        var request = CreateRequest("application/json", Encoding.UTF8.GetBytes("{}"));

        var exception = await Assert.ThrowsAsync<CreditReportImportException>(() =>
            CreditReportUploadReader.ReadAsync(request, CancellationToken.None)
        );

        Assert.Contains("not multipart form data", exception.Message);
        Assert.Contains("select a PDF", exception.Message);
    }

    /// <summary>Rejects missing and excessively long multipart boundaries.</summary>
    /// <param name="contentType">The multipart media type and optional boundary.</param>
    [Theory]
    [InlineData("multipart/form-data")]
    [InlineData(
        "multipart/form-data; boundary=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
    )]
    public async Task Rejects_invalid_boundary_with_next_step(string contentType)
    {
        var request = CreateRequest(contentType, []);

        var exception = await Assert.ThrowsAsync<CreditReportImportException>(() =>
            CreditReportUploadReader.ReadAsync(request, CancellationToken.None)
        );

        Assert.Contains("invalid multipart boundary", exception.Message);
        Assert.Contains("upload page", exception.Message);
    }

    /// <summary>Rejects a declared request size that exceeds the PDF and multipart bounds.</summary>
    [Fact]
    public async Task Rejects_oversized_declared_request_body()
    {
        var request = CreateRequest(
            $"multipart/form-data; boundary={Boundary}",
            new MemoryStream(),
            CreditReportImportFlow.MaximumPdfBytes + 256 * 1024 + 1
        );

        var exception = await Assert.ThrowsAsync<CreditReportImportException>(() =>
            CreditReportUploadReader.ReadAsync(request, CancellationToken.None)
        );

        Assert.Contains("upload exceeds", exception.Message);
        Assert.Contains("smaller report", exception.Message);
    }

    /// <summary>Rejects malformed multipart framing with a useful recovery message.</summary>
    [Fact]
    public async Task Rejects_malformed_multipart_body_with_next_step()
    {
        var request = CreateRequest(
            $"multipart/form-data; boundary={Boundary}",
            Encoding.UTF8.GetBytes("not a multipart section")
        );

        var exception = await Assert.ThrowsAsync<CreditReportImportException>(() =>
            CreditReportUploadReader.ReadAsync(request, CancellationToken.None)
        );

        Assert.Contains("malformed or exceeds the size limit", exception.Message);
        Assert.Contains("choose one PDF", exception.Message);
    }

    /// <summary>Rejects a second uploaded report file.</summary>
    [Fact]
    public async Task Rejects_duplicate_report_sections()
    {
        var request = CreateRequest(
            $"multipart/form-data; boundary={Boundary}",
            EncodeMultipart(FilePart("one.pdf", "first"), FilePart("two.pdf", "second"), Ending())
        );

        var exception = await Assert.ThrowsAsync<CreditReportImportException>(() =>
            CreditReportUploadReader.ReadAsync(request, CancellationToken.None)
        );

        Assert.Contains("exactly one PDF", exception.Message);
    }

    /// <summary>Rejects a report section without a file name.</summary>
    [Fact]
    public async Task Rejects_report_section_without_file_name()
    {
        var section =
            $"--{Boundary}\r\nContent-Disposition: form-data; name=\"report\"; filename=\"\"\r\n\r\npdf\r\n";
        var request = CreateRequest(
            $"multipart/form-data; boundary={Boundary}",
            EncodeMultipart(section, Ending())
        );

        var exception = await Assert.ThrowsAsync<CreditReportImportException>(() =>
            CreditReportUploadReader.ReadAsync(request, CancellationToken.None)
        );

        Assert.Contains("exactly one PDF", exception.Message);
        Assert.Contains("try again", exception.Message);
    }

    /// <summary>Rejects a multipart section without a valid content-disposition header.</summary>
    [Fact]
    public async Task Rejects_section_without_content_disposition()
    {
        var request = CreateRequest(
            $"multipart/form-data; boundary={Boundary}",
            EncodeMultipart($"--{Boundary}\r\nX-Other: value\r\n\r\nbody\r\n", Ending())
        );

        var exception = await Assert.ThrowsAsync<CreditReportImportException>(() =>
            CreditReportUploadReader.ReadAsync(request, CancellationToken.None)
        );

        Assert.Contains("invalid section", exception.Message);
        Assert.Contains("upload page", exception.Message);
    }

    /// <summary>Rejects duplicate upload-link tokens.</summary>
    [Fact]
    public async Task Rejects_duplicate_state_sections()
    {
        var request = CreateRequest(
            $"multipart/form-data; boundary={Boundary}",
            EncodeMultipart(
                FieldPart("state", "first-token"),
                FieldPart("state", "second-token"),
                FilePart("report.pdf", "pdf"),
                Ending()
            )
        );

        var exception = await Assert.ThrowsAsync<CreditReportImportException>(() =>
            CreditReportUploadReader.ReadAsync(request, CancellationToken.None)
        );

        Assert.Contains("duplicate link token", exception.Message);
        Assert.Contains("upload page", exception.Message);
    }

    /// <summary>Rejects a multipart form without a report file.</summary>
    [Fact]
    public async Task Rejects_missing_report_file()
    {
        var request = CreateRequest(
            $"multipart/form-data; boundary={Boundary}",
            EncodeMultipart(FieldPart("state", "synthetic-token"), Ending())
        );

        var exception = await Assert.ThrowsAsync<CreditReportImportException>(() =>
            CreditReportUploadReader.ReadAsync(request, CancellationToken.None)
        );

        Assert.Contains("No PDF was selected", exception.Message);
        Assert.Contains("text-based credit report", exception.Message);
    }

    /// <summary>Rejects a link token larger than the reader's fixed field bound.</summary>
    [Fact]
    public async Task Rejects_overlong_state_field()
    {
        var request = CreateRequest(
            $"multipart/form-data; boundary={Boundary}",
            EncodeMultipart(
                FieldPart("state", new string('a', 257)),
                FilePart("report.pdf", "pdf"),
                Ending()
            )
        );

        var exception = await Assert.ThrowsAsync<CreditReportImportException>(() =>
            CreditReportUploadReader.ReadAsync(request, CancellationToken.None)
        );

        Assert.Contains("token is too long", exception.Message);
        Assert.Contains("upload page", exception.Message);
    }

    /// <summary>Rejects a streamed PDF that exceeds the configured per-file limit.</summary>
    [Fact]
    public async Task Rejects_oversized_streamed_pdf()
    {
        using var body = new MemoryStream();
        WriteAscii(
            body,
            $"--{Boundary}\r\nContent-Disposition: form-data; name=\"report\"; filename=\"report.pdf\"\r\n\r\n"
        );
        var chunk = new byte[81920];
        var remaining = CreditReportImportFlow.MaximumPdfBytes + 1;
        while (remaining > 0)
        {
            var count = Math.Min(chunk.Length, remaining);
            body.Write(chunk, 0, count);
            remaining -= count;
        }
        WriteAscii(body, $"\r\n--{Boundary}--\r\n");
        body.Position = 0;
        var request = CreateRequest(
            $"multipart/form-data; boundary={Boundary}",
            body,
            contentLength: null
        );

        var exception = await Assert.ThrowsAsync<CreditReportImportException>(() =>
            CreditReportUploadReader.ReadAsync(request, CancellationToken.None)
        );

        Assert.Contains("PDF exceeds", exception.Message);
        Assert.Contains("Choose a smaller report", exception.Message);
    }

    private static HttpRequest CreateRequest(string? contentType, byte[] body) =>
        CreateRequest(contentType, new MemoryStream(body));

    private static HttpRequest CreateRequest(
        string? contentType,
        Stream body,
        long? contentLength = null
    )
    {
        var request = new DefaultHttpContext().Request;
        request.ContentType = contentType;
        request.Body = body;
        request.ContentLength = contentLength;
        return request;
    }

    private static byte[] EncodeMultipart(params string[] sections) =>
        Encoding.UTF8.GetBytes(string.Concat(sections));

    private static string FieldPart(string name, string value) =>
        $"--{Boundary}\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n{value}\r\n";

    private static string FilePart(string fileName, string value) =>
        $"--{Boundary}\r\nContent-Disposition: form-data; name=\"report\"; filename=\"{fileName}\"\r\nContent-Type: application/pdf\r\n\r\n{value}\r\n";

    private static string Ending() => $"--{Boundary}--\r\n";

    private static void WriteAscii(Stream stream, string value) =>
        stream.Write(Encoding.ASCII.GetBytes(value));
}
