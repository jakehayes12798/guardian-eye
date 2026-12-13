using System.Text;
using GuardianEye.Gateway;
using GuardianEye.Lens.Finance.Services;
using Microsoft.AspNetCore.Http;

namespace GuardianEye.Tests;

/// <summary>Tests which request bodies the credit-report confirmation page can read.</summary>
public sealed class CreditReportConfirmationFormTests
{
    /// <summary>Rejects a request with a file before reading its body.</summary>
    [Fact]
    public async Task Rejects_multipart_confirmation_without_reading_the_body()
    {
        using var body = new MemoryStream(
            Encoding.UTF8.GetBytes(
                "--test\r\nContent-Disposition: form-data; name=\"report\"; filename=\"example.pdf\"\r\n"
                    + "Content-Type: application/pdf\r\n\r\nsynthetic file\r\n--test--\r\n"
            )
        );
        var request = new DefaultHttpContext().Request;
        request.ContentType = "multipart/form-data; boundary=test";
        request.Body = body;
        request.ContentLength = body.Length;

        var error = await Assert.ThrowsAsync<CreditReportImportException>(() =>
            CreditReportConfirmationForm.ReadAsync(request, CancellationToken.None)
        );
        Assert.Contains("URL-encoded", error.Message);
        Assert.Contains("Return to the review page", error.Message);
        Assert.Equal(0, body.Position);
    }

    /// <summary>Accepts URL-encoded fields with a charset parameter.</summary>
    [Fact]
    public async Task Reads_url_encoded_confirmation_fields()
    {
        using var body = new MemoryStream(
            Encoding.UTF8.GetBytes("reviewed=true&page_0=Edited+report+text")
        );
        var request = new DefaultHttpContext().Request;
        request.ContentType = "application/x-www-form-urlencoded; charset=UTF-8";
        request.Body = body;
        request.ContentLength = body.Length;

        var form = await CreditReportConfirmationForm.ReadAsync(request, CancellationToken.None);

        Assert.Equal("true", form["reviewed"]);
        Assert.Equal("Edited report text", form["page_0"]);
    }
}
