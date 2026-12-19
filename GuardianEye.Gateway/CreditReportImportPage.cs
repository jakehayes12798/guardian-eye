using System.Net;
using System.Text;
using GuardianEye.Lens.Finance.Services;

namespace GuardianEye.Gateway;

/// <summary>Renders the self-contained credit-report upload and review pages.</summary>
internal static class CreditReportImportPage
{
    /// <summary>Renders the upload page with a content-security-policy nonce.</summary>
    /// <param name="nonce">The nonce allowed to run the page's inline script.</param>
    /// <returns>The self-contained HTML upload page.</returns>
    public static string Upload(string nonce) => $$"""
        <!doctype html>
        <html lang="en">
        <head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Import a credit report - GuardianEye</title>
        <style>body{font:16px/1.5 system-ui,sans-serif;max-width:760px;margin:2rem auto;padding:0 1rem;color:#17212b}h1{font-size:1.6rem}main{border:1px solid #ccd3da;border-radius:12px;padding:1.5rem}label{display:block;margin:1rem 0}button{font:inherit;padding:.6rem 1rem}#status{color:#9b1c1c}</style></head>
        <body><main>
        <h1>Import and review a credit report</h1>
        <p>Get your report from <a href="https://www.annualcreditreport.com/" target="_blank" rel="noopener noreferrer">AnnualCreditReport.com</a>, the official site. The <a href="https://www.consumerfinance.gov/ask-cfpb/how-do-i-get-a-free-copy-of-my-credit-reports-en-5/" target="_blank" rel="noopener noreferrer">CFPB says free reports are available weekly</a>. Choose one bureau and download its text-based PDF.</p>
        <p>Checking your own credit report is a soft inquiry and <a href="https://www.consumerfinance.gov/ask-cfpb/what-is-a-credit-inquiry-en-1317/" target="_blank" rel="noopener noreferrer">does not affect your credit score</a>. GuardianEye does not ask for bureau credentials.</p>
        <p>Upload one Equifax, Experian, or TransUnion PDF at a time. Scanned/image-only PDFs are not supported. The source PDF is processed for this review and is not saved. Full SSNs and dates of birth are removed; account numbers are masked.</p>
        <form method="post" action="/finance/credit-report/preview" enctype="multipart/form-data">
          <input type="hidden" name="state" id="state">
          <label>Credit report PDF <input type="file" name="report" accept="application/pdf,.pdf" required></label>
          <button type="submit" id="submit" disabled>Extract text for review</button>
        </form>
        <p id="status" role="alert">This upload link is missing or expired. Ask your assistant for a new one.</p>
        </main>
        <script nonce="{{nonce}}">
        const state = new URLSearchParams(location.hash.slice(1)).get("state");
        history.replaceState(null, "", location.pathname);
        if (state && /^[A-Za-z0-9_-]{20,100}$/.test(state)) {
          document.getElementById("state").value = state;
          document.getElementById("submit").disabled = false;
          document.getElementById("status").hidden = true;
        }
        </script></body></html>
        """;

    /// <summary>Renders a review page for an extracted credit report.</summary>
    /// <param name="preview">The temporary report draft and sanitized page text.</param>
    /// <returns>The self-contained HTML report review page.</returns>
    public static string Preview(CreditReportPreview preview)
    {
        var bureauOptions = string.Join(
            "",
            new[] { "Equifax", "Experian", "TransUnion" }.Select(name =>
                $"<option value=\"{name}\"{(name == preview.Bureau ? " selected" : "")}>{name}</option>"
            )
        );
        var pages = new StringBuilder();
        for (var index = 0; index < preview.Pages.Count; index++)
        {
            pages.Append("<details");
            if (index == 0)
                pages.Append(" open");
            pages
                .Append("><summary>Review page ")
                .Append(index + 1)
                .Append(
                    "</summary><label>Extracted text (edit or remove any content you do not want saved)<textarea name=\"page_"
                )
                .Append(index)
                .Append("\" rows=\"16\">")
                .Append(WebUtility.HtmlEncode(preview.Pages[index]))
                .Append("</textarea></label></details>");
        }

        var sections = new StringBuilder();
        foreach (var section in preview.Sections)
        {
            sections
                .Append("<details><summary>")
                .Append(WebUtility.HtmlEncode(section.Heading))
                .Append(" (page ")
                .Append(section.PageNumber)
                .Append(")</summary><dl>");
            foreach (var field in section.Fields)
            {
                sections
                    .Append("<dt>")
                    .Append(WebUtility.HtmlEncode(field.Label))
                    .Append("</dt><dd>")
                    .Append(WebUtility.HtmlEncode(field.Value))
                    .Append("</dd>");
            }
            sections.Append("</dl></details>");
        }

        var reportDate = preview.ReportDate?.ToString("yyyy-MM-dd") ?? "";
        var expires = WebUtility.HtmlEncode(preview.ExpiresAt.ToString("u"));
        return $$"""
            <!doctype html>
            <html lang="en">
            <head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Review credit report - GuardianEye</title>
            <style>:root{color-scheme:light dark}body{font:1rem/1.5 system-ui,sans-serif;max-width:900px;margin:1rem auto;padding:0 .75rem;color:CanvasText;background:Canvas;overflow-wrap:anywhere}h1{font-size:1.6rem}main{border:1px solid GrayText;border-radius:12px;padding:clamp(.75rem,4vw,1.5rem)}label{display:block;margin:1rem 0}button,input,select,textarea{font:inherit;max-width:100%;box-sizing:border-box}button{padding:.6rem 1rem;min-height:48px}textarea{display:block;width:100%;margin-top:.5rem}details{border-top:1px solid GrayText;padding:.5rem 0}:focus-visible{outline:3px solid LinkText;outline-offset:2px}#warning{border-inline-start:.25rem solid LinkText;padding-inline-start:.75rem}</style></head>
            <body><main>
            <h1>Review before saving</h1>
            <p id="warning">No report data has been saved yet. Compare the extracted text with your PDF; extraction can miss content or formatting. Save only if the report and date are correct. The uploaded PDF will not be retained.</p>
            <p>This temporary review expires at {{expires}}. To leave without saving, close this browser tab before choosing Save.</p>
            <p>Structured preview groups source lines by detected report section and separates labels from values when the PDF includes a colon. It does not interpret or invent values; categories may be incomplete, so compare every field with the report. Your edited page text is authoritative; structured fields are re-extracted from it when you confirm.</p>
            <form method="post" action="/finance/credit-report/confirm">
              <input type="hidden" name="draftToken" value="{{WebUtility.HtmlEncode(
                preview.DraftToken
            )}}">
              <input type="hidden" name="pageCount" value="{{preview.Pages.Count}}">
              <label>Bureau <select name="bureau" required>{{bureauOptions}}</select></label>
              <label>Report as-of date <input type="date" name="reportDate" value="{{reportDate}}" required></label>
              <h2>Structured section preview</h2>
              {{sections}}
              <h2>Extracted report pages</h2>
              {{pages}}
              <label><input type="checkbox" name="reviewed" value="true" required> I reviewed the extracted text and confirmed the bureau and report date.</label>
              <p>Saving adds the edited report text to GuardianEye. SSNs, dates of birth, and long account identifiers are redacted again before saving.</p>
              <button type="submit">Save reviewed report</button>
            </form>
            <h2>Leave without saving</h2>
            <p>Close this browser tab and return to GuardianEye before choosing Save. Your temporary review expires at {{expires}}.</p>
            </main></body></html>
            """;
    }

    /// <summary>Renders an escaped status message for the upload flow.</summary>
    /// <param name="title">The page title and heading.</param>
    /// <param name="message">The status message shown to the user.</param>
    /// <returns>The self-contained HTML status page.</returns>
    public static string Message(string title, string message) =>
        $$"""
            <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>{{WebUtility.HtmlEncode(
                title
            )}} - GuardianEye</title>
            <style>body{font:16px/1.5 system-ui,sans-serif;max-width:760px;margin:2rem auto;padding:0 1rem;color:#17212b}main{border:1px solid #ccd3da;border-radius:12px;padding:1.5rem}</style></head>
            <body><main><h1>{{WebUtility.HtmlEncode(title)}}</h1><p>{{WebUtility.HtmlEncode(
                message
            )}}</p></main></body></html>
            """;
}
