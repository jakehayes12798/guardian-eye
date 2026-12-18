using System.Text.Json;
using GuardianEye.Data;
using GuardianEye.Lens.Finance.Models;
using GuardianEye.Lens.Finance.Services;
using GuardianEye.Lens.Finance.Tools;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;

namespace GuardianEye.Tests;

public sealed class CreditReportLiabilitySourceTests
{
    [Theory]
    [InlineData("Equifax", "Creditor", "Current Balance", "Scheduled Monthly Payment")]
    [InlineData("Experian", "Account Name", "Balance", "Monthly Payment")]
    [InlineData("TransUnion", "Lender Name", "Account Balance", "Scheduled Payment")]
    public void Reads_separate_labeled_tradelines_and_only_supplied_values(
        string bureau,
        string nameLabel,
        string balanceLabel,
        string paymentLabel
    )
    {
        var text = $"""
            {bureau} Credit Report
            Personal Information
            Name: Synthetic Person
            Accounts
            {nameLabel}: Fixture Education
            Account Number: AB12-3456-7890
            Account Type: Student Loan
            Account Status: Open
            {balanceLabel}: $1,234.56
            {paymentLabel}: 27.03
            Original Loan Amount: $2,000.00
            Past Due Amount: $0.00
            Interest Rate: 2.25%
            Next Payment Due Date: 2025-11-14
            {nameLabel}: Fixture Credit
            Account Number: 1234XXXX
            Account Type: Credit Card
            Credit Limit: $300.00
            Last Payment: $9.00
            Inquiries
            Creditor: Unrelated Inquiry
            Balance: $500.00
            """;
        var parsed = new CreditReportPdfParser().Parse(
            new MemoryStream(CreditReportPdfParserTests.SyntheticPdf(text.Split('\n')))
        );
        var report = new CreditReport
        {
            Bureau = bureau,
            ExtractedPages = JsonSerializer.Serialize(parsed.Pages),
        };
        var accounts = new CreditReportLiabilitySource().Read(report);
        Assert.Collection(
            accounts,
            row =>
            {
                Assert.Equal("Fixture Education", row.Creditor);
                Assert.Equal("7890", row.AccountEnding);
                Assert.Equal("student_loan", row.Type);
                Assert.Equal("Open", row.Status);
                Assert.Equal(1234.56m, row.Balance);
                Assert.Equal(27.03m, row.ScheduledPayment);
                Assert.Equal(2000m, row.OriginalAmount);
                Assert.Equal(0m, row.PastDueAmount);
                Assert.Equal(2.25m, row.InterestRate);
                Assert.Equal(new DateOnly(2025, 11, 14), row.NextDueDate);
                Assert.Null(row.RepaymentPlan);
            },
            row =>
            {
                Assert.Equal("credit_card", row.Type);
                Assert.Equal(300m, row.CreditLimit);
                Assert.Null(row.AccountEnding);
                Assert.Null(row.Balance);
                Assert.Null(row.ScheduledPayment);
                Assert.Null(row.InterestRate);
            }
        );
    }
}

[Collection("db")]
public sealed class LiabilityFlowTests(DbFixture fx)
{
    private LiabilityTools Tools =>
        new(
            fx.Get<IDbContextFactory<GuardianEye.Lens.Finance.FinanceDbContext>>(),
            fx.Get<AccessService>(),
            fx.Get<LiabilityLedger>()
        );

    [DbFact]
    public async Task Backfills_matches_deduplicates_and_removes_only_the_deleted_reports_observations()
    {
        var owner = fx.NewPerson();
        var date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-100);
        var old = await SeedReportAsync(owner.Id, date, "Fixture Education", "0176", "500");
        using var caller = DbFixture.As(owner.Login);
        using var first = JsonDocument.Parse(await Tools.ListAsync());
        var initial = first.RootElement.GetProperty("liabilities")[0];
        var id = initial.GetProperty("liabilityId").GetGuid();
        Assert.Equal(old, initial.GetProperty("source").GetProperty("snapshotId").GetGuid());
        Assert.True(first.RootElement.GetProperty("reminder").GetProperty("due").GetBoolean());

        var afterDate = date.AddDays(1);
        var after = await ConfirmAsync(owner.Login, afterDate, "fixture  education", "0176", "300");
        var repeated = await ConfirmAsync(
            owner.Login,
            afterDate,
            "fixture  education",
            "0176",
            "300"
        );
        Assert.Equal(after.ReportId, repeated.ReportId);
        Assert.True(repeated.WasDuplicate);
        using var history = JsonDocument.Parse(await Tools.HistoryAsync(id.ToString()));
        var observations = history.RootElement.GetProperty("observations");
        Assert.Equal(2, observations.GetArrayLength());
        Assert.Equal(300, observations[0].GetProperty("balance").GetDecimal());
        Assert.Equal(JsonValueKind.Null, observations[0].GetProperty("scheduledPayment").ValueKind);
        Assert.Equal(99, observations[0].GetProperty("source").GetProperty("ageDays").GetInt32());

        var flow = fx.Get<CreditReportImportFlow>();
        await flow.DeleteAsync("me", after.ReportId.ToString());
        using var remaining = JsonDocument.Parse(await Tools.HistoryAsync(id.ToString()));
        Assert.Equal(1, remaining.RootElement.GetProperty("observations").GetArrayLength());
        await flow.DeleteAsync("me", old.ToString());
        await using var db = fx.Finance();
        Assert.False(await db.Liabilities.AnyAsync(row => row.SubjectId == owner.Id));
        Assert.False(await db.LiabilityObservations.AnyAsync(row => row.SubjectId == owner.Id));
    }

    [DbFact]
    public async Task Reused_mask_waits_for_explicit_resolution_without_collapsing_accounts()
    {
        var owner = fx.NewPerson();
        var date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-15);
        await SeedReportAsync(
            owner.Id,
            date,
            "Fixture Lender",
            "0462",
            "500",
            """
            Creditor: Fixture Lender
            Account Number: [ACCOUNT ENDING 0462]
            Balance: $700.00
            """
        );
        using var caller = DbFixture.As(owner.Login);
        await ConfirmAsync(owner.Login, date.AddDays(1), "Fixture Lender", "0462", "420");
        using var inspected = JsonDocument.Parse(await Tools.ListAsync());
        var pending = inspected.RootElement.GetProperty("pending")[0];
        var candidates = pending.GetProperty("candidateLiabilityIds");
        Assert.Equal(2, candidates.GetArrayLength());
        Assert.Equal(2, inspected.RootElement.GetProperty("liabilities").GetArrayLength());
        var observationId = pending.GetProperty("observationId").GetGuid().ToString();
        var selected = candidates[0].GetGuid().ToString();
        var error = await Assert.ThrowsAsync<McpException>(() =>
            Tools.ResolveAsync(observationId, Guid.NewGuid().ToString())
        );
        Assert.Contains("Refresh list_liabilities", error.Message);

        await Tools.ResolveAsync(observationId, selected);
        await Tools.ResolveAsync(observationId, selected);
        using var after = JsonDocument.Parse(await Tools.ListAsync());
        Assert.Equal(0, after.RootElement.GetProperty("pending").GetArrayLength());
        using var history = JsonDocument.Parse(await Tools.HistoryAsync(selected));
        Assert.Equal(2, history.RootElement.GetProperty("observations").GetArrayLength());
        await using var db = fx.Finance();
        Assert.Equal(
            1,
            await db.ChangeLog.CountAsync(row =>
                row.SubjectId == owner.Id && row.Action == "resolve_match"
            )
        );
    }

    [DbFact]
    public async Task Liability_reads_require_sensitive_access_audit_outcomes_and_check_ownership()
    {
        var owner = fx.NewPerson();
        var standard = fx.NewPerson();
        var sensitive = fx.NewPerson();
        var outsider = fx.NewPerson();
        var date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
        await SeedReportAsync(owner.Id, date, "Fixture Private Creditor", "0482", "650");
        await using (var core = fx.Core())
        {
            foreach (
                var (granteeId, includesSensitive) in new[]
                {
                    (standard.Id, false),
                    (sensitive.Id, true),
                }
            )
                core.AccessGrants.Add(
                    new AccessGrant
                    {
                        HouseholdId = fx.HouseholdId,
                        SubjectId = owner.Id,
                        GranteeId = granteeId,
                        Domain = AccessService.Domain,
                        IncludesSensitive = includesSensitive,
                    }
                );
            await core.SaveChangesAsync();
        }

        using (DbFixture.As(standard.Login))
        {
            var error = await Assert.ThrowsAsync<McpException>(() =>
                Tools.ListAsync(owner.Id.ToString())
            );
            Assert.Contains("sensitive data", error.Message);
            Assert.DoesNotContain("Fixture Private Creditor", error.Message);
        }
        Guid liabilityId;
        using (DbFixture.As(sensitive.Login))
        {
            using var list = JsonDocument.Parse(await Tools.ListAsync(owner.Id.ToString()));
            liabilityId = list
                .RootElement.GetProperty("liabilities")[0]
                .GetProperty("liabilityId")
                .GetGuid();
            var error = await Assert.ThrowsAsync<McpException>(() =>
                Tools.ResolveAsync(Guid.NewGuid().ToString(), "new", owner.Id.ToString())
            );
            Assert.Contains("Only the person or their active guardian", error.Message);
        }
        using (DbFixture.As(outsider.Login))
        {
            var error = await Assert.ThrowsAsync<McpException>(() =>
                Tools.HistoryAsync(liabilityId.ToString())
            );
            Assert.Contains("unavailable for the selected person", error.Message);
            Assert.DoesNotContain("Fixture Private Creditor", error.Message);
        }
        using (DbFixture.As(owner.Login))
            await Tools.HistoryAsync(liabilityId.ToString());

        await using var audit = fx.Core();
        var logs = await audit
            .AccessLog.AsNoTracking()
            .Where(row =>
                row.SubjectId == owner.Id
                && (row.Tool == "list_liabilities" || row.Tool == "get_liability_history")
            )
            .ToListAsync();
        Assert.Contains(logs, row => row.Tool == "list_liabilities" && row.Outcome == "denied");
        Assert.Contains(logs, row => row.Tool == "list_liabilities" && row.Outcome == "allowed");
        Assert.Contains(logs, row =>
            row.Tool == "get_liability_history" && row.Outcome == "allowed"
        );
    }

    private async Task<Guid> SeedReportAsync(
        Guid personId,
        DateOnly date,
        string creditor,
        string ending,
        string balance,
        string? extra = null
    )
    {
        var report = new CreditReport
        {
            HouseholdId = fx.HouseholdId,
            SubjectId = personId,
            Bureau = CreditReportBureaus.Experian,
            ReportDate = date,
            ContentHash = Guid.NewGuid().ToString("N"),
            PageCount = 1,
            ExtractedPages = JsonSerializer.Serialize(
                new[] { string.Join('\n', Lines(date, creditor, ending, balance)) + "\n" + extra }
            ),
        };
        await using var db = fx.Finance();
        db.CreditReports.Add(report);
        await db.SaveChangesAsync();
        return report.Id;
    }

    private async Task<CreditReportImportCompletion> ConfirmAsync(
        string login,
        DateOnly date,
        string creditor,
        string ending,
        string balance
    )
    {
        var flow = fx.Get<CreditReportImportFlow>();
        string url;
        using (DbFixture.As(login))
            (url, _, _) = await flow.StartAsync("me");
        var token = url[(url.IndexOf("#state=", StringComparison.Ordinal) + 7)..];
        var preview = await flow.PreviewAsync(
            token,
            CreditReportPdfParserTests.SyntheticPdf(Lines(date, creditor, ending, balance))
        );
        return await flow.ConfirmAsync(
            preview.DraftToken,
            CreditReportBureaus.Experian,
            date,
            preview.Pages
        );
    }

    private static string[] Lines(DateOnly date, string creditor, string ending, string balance) =>
        [
            "Experian Credit Report",
            $"Report Date: {date:MM/dd/yyyy}",
            "Accounts",
            $"Creditor: {creditor}",
            $"Account Number: [ACCOUNT ENDING {ending}]",
            "Account Type: Student Loan",
            $"Balance: ${balance}",
        ];
}
