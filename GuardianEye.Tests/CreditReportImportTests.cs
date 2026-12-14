using System.Globalization;
using System.Text;
using System.Text.Json;
using GuardianEye.Core.Auditing;
using GuardianEye.Data;
using GuardianEye.Lens.Finance.Models;
using GuardianEye.Lens.Finance.Services;
using GuardianEye.Lens.Finance.Tools;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Tests;

public sealed class CreditReportPdfParserTests
{
    [Theory]
    [InlineData("Equifax")]
    [InlineData("Experian")]
    [InlineData("TransUnion")]
    public void Detects_each_supported_bureau(string bureau)
    {
        var parsed = new CreditReportPdfParser().Parse(
            new MemoryStream(
                SyntheticPdf(
                    $"{bureau} Credit Report",
                    "This synthetic report includes enough selectable text for validation."
                )
            )
        );

        Assert.Equal(bureau, parsed.DetectedBureau);
    }

    [Fact]
    public void Extracts_all_selectable_text_and_redacts_sensitive_identifiers()
    {
        var parsed = new CreditReportPdfParser().Parse(
            new MemoryStream(
                SyntheticPdf(
                    "Experian Credit Report",
                    "Report Date: 01/15/2025",
                    "SSN: 123-45-6789",
                    "Date of Birth: 01/02/1980",
                    "Birth Date: February 3, 1981",
                    "Name: Example Person; D.O.B.: 04/05/1982; Account Status: Open",
                    "Account Number: 1234 5678 9012",
                    "Account Number: AB12-3456-7890",
                    "Account Number: 1234-ABCD-5678",
                    "Acct No: AB1234567890",
                    "Account: 12345678",
                    "Creditor: Nelnet Student Loan"
                )
            )
        );
        var text = string.Join('\n', parsed.Pages);

        Assert.Equal("Experian", parsed.DetectedBureau);
        Assert.True(parsed.DetectedReportDate is not null, text);
        Assert.Equal(new DateOnly(2025, 1, 15), parsed.DetectedReportDate);
        Assert.Contains("Nelnet Student Loan", text);
        Assert.Contains("SSN: [REDACTED]", text);
        Assert.Contains("Date of Birth: [REDACTED]", text);
        Assert.Contains("[ACCOUNT ENDING 9012]", text);
        Assert.Contains("[ACCOUNT ENDING 7890]", text);
        Assert.Contains("[ACCOUNT ENDING 5678]", text);
        Assert.DoesNotContain("123-45-6789", text);
        Assert.DoesNotContain("01/02/1980", text);
        Assert.DoesNotContain("February 3, 1981", text);
        Assert.DoesNotContain("04/05/1982", text);
        Assert.Contains("Name: Example Person; D.O.B.: [REDACTED]; Account Status: Open", text);
        Assert.DoesNotContain("123456789012", text);
        Assert.DoesNotContain("1234 5678 9012", text);
        Assert.DoesNotContain("AB1234567890", text);
        Assert.DoesNotContain("AB12-3456-7890", text);
        Assert.DoesNotContain("1234-ABCD-5678", text);
        Assert.DoesNotContain("ABCD", text);
        Assert.DoesNotContain("3456", text);
        Assert.DoesNotContain("12345678", text);
    }

    /// <summary>Checks that year-first birth dates are redacted and the report date is preserved.</summary>
    /// <param name="label">The synthetic birth-date field label.</param>
    /// <param name="date">The synthetic year-first date to redact.</param>
    [Theory]
    [InlineData("Date of Birth", "1980-01-02")]
    [InlineData("DOB", "1980/01/02")]
    public void Redacts_year_first_birth_dates(string label, string date)
    {
        var parsed = new CreditReportPdfParser().Parse(
            new MemoryStream(
                SyntheticPdf(
                    "Experian Credit Report",
                    "Report Date: 01/15/2025",
                    $"{label}: {date}"
                )
            )
        );

        var page = Assert.Single(parsed.Pages);
        Assert.Contains($"{label}: [REDACTED]", page);
        Assert.DoesNotContain(date, page);
        Assert.Equal(new DateOnly(2025, 1, 15), parsed.DetectedReportDate);
    }

    [Fact]
    public void Organizes_source_fields_across_report_sections_without_interpreting_values()
    {
        var parsed = new CreditReportPdfParser().Parse(
            new MemoryStream(
                SyntheticPdf(
                    "Experian Credit Report",
                    "Personal Information",
                    "Name: Example Person",
                    "Credit Scores",
                    "FICO Score: 720",
                    "Accounts",
                    "Creditor: Nelnet Student Loan",
                    "Balance: $12,345",
                    "Collections",
                    "Agency: Example Collections",
                    "Inquiries",
                    "Creditor: Example Bank",
                    "Public Records",
                    "Bankruptcy: None"
                )
            )
        );

        Assert.Contains(
            parsed.Sections,
            section =>
                section.Category == "personal_information"
                && section.Fields.Any(field =>
                    field.Label == "Name" && field.Value == "Example Person"
                )
        );
        Assert.Contains(
            parsed.Sections,
            section =>
                section.Category == "scores"
                && section.Fields.Any(field => field.Label == "FICO Score" && field.Value == "720")
        );
        Assert.Contains(
            parsed.Sections,
            section =>
                section.Category == "tradelines"
                && section.Fields.Any(field => field.Label == "Balance" && field.Value == "$12,345")
        );
        Assert.Contains(parsed.Sections, section => section.Category == "collections");
        Assert.Contains(parsed.Sections, section => section.Category == "inquiries");
        Assert.Contains(parsed.Sections, section => section.Category == "public_records");
        Assert.Contains(
            parsed.Sections.SelectMany(section => section.Fields),
            field => field.Label == "Bankruptcy" && field.Value == "None"
        );
    }

    [Fact]
    public void Orders_words_horizontally_within_a_line_when_baselines_differ()
    {
        var parsed = new CreditReportPdfParser().Parse(
            new MemoryStream(SyntheticPdfWithMisalignedWords())
        );

        Assert.Contains("Balance: $123", string.Join('\n', parsed.Pages));
    }

    [Fact]
    public void Rejects_scanned_or_unrecognized_and_malformed_pdfs_with_actionable_errors()
    {
        var parser = new CreditReportPdfParser();

        var imageOnly = Assert.Throws<CreditReportImportException>(() =>
            parser.Parse(new MemoryStream(SyntheticPdf(" ")))
        );
        Assert.Contains("Scanned or image-only", imageOnly.Message);

        var unknownBureau = Assert.Throws<CreditReportImportException>(() =>
            parser.Parse(
                new MemoryStream(
                    SyntheticPdf(
                        "Sample credit report",
                        "This report contains selectable text but no supported bureau name."
                    )
                )
            )
        );
        Assert.Contains("does not identify", unknownBureau.Message);

        var malformed = Assert.Throws<CreditReportImportException>(() =>
            parser.Parse(new MemoryStream(Encoding.ASCII.GetBytes("not a PDF")))
        );
        Assert.Contains("diagnostic reference", malformed.Message);
    }

    internal static byte[] SyntheticPdf(params string[] lines)
    {
        var content =
            "BT /F1 12 Tf 14 TL 72 720 Td "
            + string.Join(" T* ", lines.Select(line => $"({EscapePdfString(line)}) Tj"))
            + " ET";
        return BuildPdf(content);
    }

    internal static byte[] SyntheticPdfWithMisalignedWords() =>
        BuildPdf(
            "BT /F1 12 Tf 14 TL 72 760 Td (Experian Credit Report) Tj T* (This synthetic report includes enough selectable text for validation.) Tj ET "
                + "BT /F1 12 Tf 130 720 Td ($123) Tj 1 0 0 1 72 719.5 Tm (Balance:) Tj ET"
        );

    private static byte[] BuildPdf(string content)
    {
        var contentLength = Encoding.ASCII.GetByteCount(content);
        var objects = new[]
        {
            "",
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {contentLength} >>\nstream\n{content}\nendstream",
        };
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int> { 0 };
        for (var index = 1; index < objects.Length; index++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(pdf.ToString()));
            pdf.Append(index).Append(" 0 obj\n").Append(objects[index]).Append("\nendobj\n");
        }
        var xrefOffset = Encoding.ASCII.GetByteCount(pdf.ToString());
        pdf.Append("xref\n0 ").Append(objects.Length).Append("\n");
        pdf.Append("0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1))
            pdf.Append(offset.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        pdf.Append("trailer\n<< /Size ")
            .Append(objects.Length)
            .Append(" /Root 1 0 R >>\nstartxref\n")
            .Append(xrefOffset)
            .Append("\n%%EOF");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    private static string EscapePdfString(string value) =>
        value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("(", "\\(", StringComparison.Ordinal)
            .Replace(")", "\\)", StringComparison.Ordinal);
}

[Collection("db")]
public sealed class CreditReportImportFlowTests(DbFixture fx)
{
    [DbFact]
    public async Task Concurrent_confirmations_from_independent_drafts_save_one_duplicate_report()
    {
        var person = fx.NewPerson();
        var flow = fx.Get<CreditReportImportFlow>();
        var reportDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-3);
        var pdf = CreditReportPdfParserTests.SyntheticPdf(
            "Experian Credit Report",
            $"Report Date: {reportDate:MM/dd/yyyy}",
            "Creditor: Example Student Loan",
            "Account Status: Open"
        );

        async Task<CreditReportPreview> CreateDraftAsync()
        {
            string url;
            using (DbFixture.As(person.Login))
                (url, _, _) = await flow.StartAsync("me");
            var token = url[(url.IndexOf("#state=", StringComparison.Ordinal) + 7)..];
            return await flow.PreviewAsync(token, pdf.ToArray());
        }

        var firstDraft = await CreateDraftAsync();
        var secondDraft = await CreateDraftAsync();
        var confirmations = await Task.WhenAll(
            flow.ConfirmAsync(firstDraft.DraftToken, "Experian", reportDate, firstDraft.Pages),
            flow.ConfirmAsync(secondDraft.DraftToken, "Experian", reportDate, secondDraft.Pages)
        );

        Assert.Equal(confirmations[0].ReportId, confirmations[1].ReportId);
        Assert.Single(confirmations, result => !result.WasDuplicate);
        Assert.Single(confirmations, result => result.WasDuplicate);
        await using var db = fx.Finance();
        Assert.Single(
            await db.CreditReports.Where(report => report.SubjectId == person.Id).ToListAsync()
        );
    }

    [DbFact]
    public async Task Upload_requires_review_is_idempotent_and_limits_report_access()
    {
        var person = fx.NewPerson();
        var flow = fx.Get<CreditReportImportFlow>();
        var tokenWithUnderscore = await Assert.ThrowsAsync<CreditReportImportException>(() =>
            flow.PreviewAsync(
                "valid_token",
                CreditReportPdfParserTests.SyntheticPdf("Experian Credit Report")
            )
        );
        Assert.Contains("expired or was already used", tokenWithUnderscore.Message);
        string url;
        using (DbFixture.As(person.Login))
            (url, _, _) = await flow.StartAsync("me");
        Assert.StartsWith("https://gateway.test.example/finance/credit-report/import#state=", url);
        var state = url[(url.IndexOf("#state=", StringComparison.Ordinal) + 7)..];

        var malformed = Encoding.ASCII.GetBytes("not a pdf");
        await Assert.ThrowsAsync<CreditReportImportException>(() =>
            flow.PreviewAsync(state, malformed)
        );
        Assert.All(malformed, value => Assert.Equal(0, value));

        var reportDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-7);
        var pdf = CreditReportPdfParserTests.SyntheticPdf(
            "Experian Credit Report",
            $"Report Date: {reportDate:MM/dd/yyyy}",
            "SSN: 123-45-6789",
            "Date of Birth: 1980-01-02",
            "Account Number: 123456789012",
            "Account Number: 1234-ABCD-5678",
            "Creditor: Nelnet Student Loan",
            "Account Status: Open"
        );
        var preview = await flow.PreviewAsync(state, pdf);
        Assert.All(pdf, value => Assert.Equal(0, value));
        Assert.Equal("Experian", preview.Bureau);
        Assert.Equal(reportDate, preview.ReportDate);
        var previewText = string.Join('\n', preview.Pages);
        Assert.Contains("Nelnet Student Loan", previewText);
        Assert.DoesNotContain("123-45-6789", previewText);
        Assert.Contains("Date of Birth: [REDACTED]", previewText);
        Assert.DoesNotContain("1980-01-02", previewText);
        Assert.DoesNotContain("1234-ABCD-5678", previewText);

        await using (var db = fx.Finance())
            Assert.Empty(
                await db.CreditReports.Where(report => report.SubjectId == person.Id).ToListAsync()
            );
        await Assert.ThrowsAsync<CreditReportImportException>(() =>
            flow.ConfirmAsync(preview.DraftToken, "Experian", null, preview.Pages)
        );
        var reviewedPages = preview
            .Pages.Select(page =>
                page.Replace(
                        "Creditor: Nelnet Student Loan",
                        "Creditor: Nelnet Student Loan (verified)",
                        StringComparison.Ordinal
                    )
                    .Replace("SSN: [REDACTED]", "SSN: 123-45-6789", StringComparison.Ordinal)
                    .Replace(
                        "Date of Birth: [REDACTED]",
                        "Date of Birth: 1980/01/02",
                        StringComparison.Ordinal
                    )
            )
            .ToArray();
        var saved = await flow.ConfirmAsync(
            preview.DraftToken,
            "Experian",
            reportDate,
            reviewedPages
        );
        Assert.False(saved.WasDuplicate);
        await using (var db = fx.Finance())
        {
            var audit = await db
                .ChangeLog.AsNoTracking()
                .SingleAsync(entry =>
                    entry.RecordId == saved.ReportId && entry.Kind == "credit_report"
                );
            Assert.Equal("import", audit.Action);
            Assert.DoesNotContain("Nelnet", audit.After);
            Assert.DoesNotContain("123-45-6789", audit.After);
        }

        string duplicateUrl;
        using (DbFixture.As(person.Login))
            (duplicateUrl, _, _) = await flow.StartAsync("me");
        var duplicateState = duplicateUrl[
            (duplicateUrl.IndexOf("#state=", StringComparison.Ordinal) + 7)..
        ];
        var duplicatePdf = CreditReportPdfParserTests.SyntheticPdf(
            "Experian Credit Report",
            $"Report Date: {reportDate:MM/dd/yyyy}",
            "SSN: 123-45-6789",
            "Date of Birth: 01/02/1980",
            "Account Number: 123456789012",
            "Account Number: 1234-ABCD-5678",
            "Creditor: Nelnet Student Loan (verified)",
            "Account Status: Open"
        );
        var duplicatePreview = await flow.PreviewAsync(duplicateState, duplicatePdf);
        var duplicate = await flow.ConfirmAsync(
            duplicatePreview.DraftToken,
            "Experian",
            reportDate,
            duplicatePreview.Pages
        );
        Assert.True(duplicate.WasDuplicate);
        Assert.Equal(saved.ReportId, duplicate.ReportId);

        var tools = fx.Get<FinanceTools>();
        using (DbFixture.As(person.Login))
        {
            var data = await tools.GetCreditReportData(saved.ReportId.ToString(), "me");
            Assert.Contains("Nelnet Student Loan (verified)", data);
            Assert.Contains("\"category\":\"tradelines\"", data);
            Assert.Contains(
                "\"label\":\"Creditor\",\"value\":\"Nelnet Student Loan (verified)\"",
                data
            );
            Assert.DoesNotContain("123-45-6789", data);
            Assert.DoesNotContain("1980-01-02", data);
            Assert.DoesNotContain("1980/01/02", data);
            Assert.DoesNotContain("1234-ABCD-5678", data);
            var search = await tools.SearchCreditReportData(
                saved.ReportId.ToString(),
                "Nelnet",
                "me"
            );
            Assert.Contains("Nelnet Student Loan (verified)", search);
            Assert.Contains("\"structuredMatches\"", search);
        }

        var stranger = fx.NewPerson();
        using (DbFixture.As(stranger.Login))
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.ListCreditReports(person.Name)
            );
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.DeleteCreditReport(saved.ReportId.ToString(), person.Name)
            );
        }
        var standardShare = fx.NewPerson();
        var sensitiveShare = fx.NewPerson();
        await using (var core = fx.Core())
        {
            core.AccessGrants.AddRange(
                new AccessGrant
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = person.Id,
                    GranteeId = standardShare.Id,
                    Domain = "finance",
                    CreatedBy = person.Id,
                },
                new AccessGrant
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = person.Id,
                    GranteeId = sensitiveShare.Id,
                    Domain = "finance",
                    IncludesSensitive = true,
                    CreatedBy = person.Id,
                }
            );
            await core.SaveChangesAsync();
        }
        using (DbFixture.As(standardShare.Login))
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.ListCreditReports(person.Name)
            );
            using var balances = JsonDocument.Parse(await tools.GetAccountBalances(person.Name));
            Assert.False(
                balances
                    .RootElement.GetProperty("creditReportFreshness")
                    .GetProperty("available")
                    .GetBoolean()
            );
        }
        using (DbFixture.As(sensitiveShare.Login))
        {
            Assert.Contains(saved.ReportId.ToString(), await tools.ListCreditReports(person.Name));
        }
        using (DbFixture.As(person.Login))
        {
            var deleted = await tools.DeleteCreditReport(saved.ReportId.ToString(), "me");
            Assert.Contains("\"deleted\":true", deleted);
        }
        await using var verify = fx.Finance();
        Assert.Empty(
            await verify.CreditReports.Where(report => report.SubjectId == person.Id).ToListAsync()
        );
        var deletionAudit = await verify
            .ChangeLog.AsNoTracking()
            .SingleAsync(entry => entry.RecordId == saved.ReportId && entry.Action == "delete");
        Assert.DoesNotContain("Nelnet", deletionAudit.Before);
    }

    [DbFact]
    public async Task Reminder_uses_report_as_of_date_and_90_day_boundary()
    {
        var person = fx.NewPerson();
        await using (var db = fx.Finance())
        {
            db.CreditReports.Add(
                new CreditReport
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = person.Id,
                    Bureau = "Equifax",
                    ReportDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-90),
                    PageCount = 1,
                    ContentHash = Guid.NewGuid().ToString("N").PadRight(64, '0'),
                    ExtractedPages = JsonSerializer.Serialize(new[] { "Synthetic report text" }),
                }
            );
            await db.SaveChangesAsync();
        }

        var tools = fx.Get<FinanceTools>();
        using (DbFixture.As(person.Login))
        {
            var due = JsonDocument.Parse(await tools.ListCreditReports("me"));
            Assert.True(due.RootElement.GetProperty("reminder").GetProperty("due").GetBoolean());
            Assert.Contains(
                "90 days old",
                due.RootElement.GetProperty("reminder").GetProperty("message").GetString()
            );
        }

        await using (var db = fx.Finance())
        {
            var report = await db.CreditReports.SingleAsync(item => item.SubjectId == person.Id);
            report.ReportDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-89);
            report.ImportedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }
        using (DbFixture.As(person.Login))
        {
            var notDue = JsonDocument.Parse(await tools.ListCreditReports("me"));
            Assert.False(
                notDue.RootElement.GetProperty("reminder").GetProperty("due").GetBoolean()
            );
        }
    }
}
