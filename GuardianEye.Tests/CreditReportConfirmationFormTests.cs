using System.Text;
using GuardianEye.Gateway;
using GuardianEye.Lens.Finance.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace GuardianEye.Tests;

/// <summary>Tests which request bodies the credit-report confirmation page can read.</summary>
public sealed class CreditReportConfirmationFormTests
{
    /// <summary>Explains both ways out before and after the editable report without submitting on leave.</summary>
    [Fact]
    public void Review_explains_saving_and_expiry_around_a_multi_page_report()
    {
        var review = new CreditReportPreview(
            "synthetic-draft",
            "Equifax",
            new DateOnly(2030, 1, 1),
            ["Example page one", "Example page two <unsafe>"],
            [],
            new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero)
        );
        var page = CreditReportImportPage.Preview(review);
        Assert.Contains("No report data has been saved yet", page);
        Assert.Contains("Example page two &lt;unsafe&gt;", page);
        Assert.Contains("Save reviewed report", page);
        Assert.Contains("Leave without saving", page);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(page, "2030-01-01 12:00:00Z").Count);
        Assert.True(page.IndexOf("Leave without saving", StringComparison.Ordinal) >
            page.IndexOf("</form>", StringComparison.Ordinal));
    }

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

    /// <summary>Turns an oversized edited field into an actionable confirmation error.</summary>
    [Fact]
    public async Task Rejects_an_edited_field_that_exceeds_the_form_limit()
    {
        using var body = new MemoryStream(
            Encoding.UTF8.GetBytes("reviewed=true&page_0=Edited+report+text")
        );
        var context = new DefaultHttpContext();
        var request = context.Request;
        request.ContentType = "application/x-www-form-urlencoded";
        request.Body = body;
        request.ContentLength = body.Length;
        context.Features.Set<IFormFeature>(
            new FormFeature(request, new FormOptions { ValueLengthLimit = 8 })
        );

        var error = await Assert.ThrowsAsync<CreditReportImportException>(() =>
            CreditReportConfirmationForm.ReadAsync(request, CancellationToken.None)
        );

        Assert.Contains("too long", error.Message);
        Assert.Contains("shorten", error.Message);
    }
}
