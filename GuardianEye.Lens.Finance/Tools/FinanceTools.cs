using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using GuardianEye.Lens.Finance.Models;
using GuardianEye.Lens.Finance.Services;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;

namespace GuardianEye.Lens.Finance.Tools;

/// <summary>
/// Finance tools. Every call resolves the caller to a person and applies the ADR-0017 rules in <see cref="AccessService">AccessService</see>
/// (own accounts, a child's accounts as active guardian, or accounts another person has shared with <c>Domain = "finance"</c>).
/// No tool ever returns an access token, public token or secret. Tool descriptions are guidance for the assistant, not a security boundary.
/// </summary>
[McpServerToolType]
public class FinanceTools(
    IDbContextFactory<FinanceDbContext> dbFactory,
    AccessService access,
    PlaidWebLink? link = null,
    CreditReportImportFlow? creditReportImport = null
)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    /// <summary>Sent with every balance so a cached figure is never presented as live.</summary>
    private const string BalanceNote =
        "Balances are the figures Plaid last had for the bank (cached; typically refreshed about once a day), not live. retrievedAt is when GuardianEye last asked Plaid, not when the bank last updated them.";

    private static string Ser(object o) => JsonSerializer.Serialize(o, Json);

    private static DateOnly? ParseDate(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null
        : DateOnly.TryParseExact(
            s.Trim(),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var d
        )
            ? d
        : throw new ArgumentException($"'{s}' is not a date. Use yyyy-MM-dd.");

    [
        McpServerTool(Name = "list_plaid_connections", ReadOnly = true),
        Description(
            "Use this to see which banks are linked for a person (person is a name or 'me'): each connection's institution, status, when it last synced and any error. A status of needs-reconnect means the bank needs a new sign-in: offer start_plaid_link with that connection's itemId. Only connections the signed-in person may see are listed. Never guess; say when nothing is linked."
        )
    ]
    public async Task<string> ListPlaidConnections(string? person = null)
    {
        var (subject, caller) = await access.ResolveAsync(person, "list_plaid_connections");
        await using var db = await dbFactory.CreateDbContextAsync();
        var items = await db
            .PlaidItems.AsNoTracking()
            .Where(i => i.SubjectId == subject.Id)
            .OrderBy(i => i.InstitutionName)
            .ToListAsync();
        await access.LogReadAsync(caller, subject.Id, "list_plaid_connections", items.Count);
        return Ser(
            new
            {
                person = subject.Name,
                connections = items.Select(i => new
                {
                    itemId = i.ItemId,
                    institution = i.InstitutionName,
                    status = i.Status,
                    connectedAt = i.ConnectedAt,
                    lastSyncedAt = i.LastSyncedAt,
                    lastError = i.LastError,
                }),
            }
        );
    }

    [
        McpServerTool(Name = "list_finance_accounts", ReadOnly = true),
        Description(
            "Use this to list a person's bank and card accounts (person is a name or 'me'), with each account's id, institution, type, last four digits and latest balance. Use account ids with get_transactions. Only accounts the signed-in person may see are returned."
        )
    ]
    public async Task<string> ListFinanceAccounts(string? person = null)
    {
        var (subject, caller) = await access.ResolveAsync(person, "list_finance_accounts");
        await using var db = await dbFactory.CreateDbContextAsync();
        var rows = await (
            from a in db.Accounts.AsNoTracking()
            join i in db.PlaidItems.AsNoTracking() on a.PlaidItemId equals i.Id
            where a.SubjectId == subject.Id
            orderby i.InstitutionName, a.Name
            select new { a, i.InstitutionName }
        ).ToListAsync();
        await access.LogReadAsync(caller, subject.Id, "list_finance_accounts", rows.Count);
        return Ser(
            new
            {
                person = subject.Name,
                balanceNote = BalanceNote,
                creditReportFreshness = await CreditReportFreshnessAsync(
                    db,
                    subject.Id,
                    subject.Reach == Reach.All
                ),
                accounts = rows.Select(r => new
                {
                    id = r.a.Id,
                    institution = r.InstitutionName,
                    name = r.a.Name,
                    officialName = r.a.OfficialName,
                    mask = r.a.Mask,
                    type = r.a.Type,
                    subtype = r.a.Subtype,
                    currentBalance = r.a.CurrentBalance,
                    availableBalance = r.a.AvailableBalance,
                    currency = r.a.IsoCurrencyCode,
                    retrievedAt = r.a.UpdatedAt,
                }),
            }
        );
    }

    [
        McpServerTool(Name = "get_account_balances", ReadOnly = true),
        Description(
            "Use this for how much is in a person's accounts (person is a name or 'me'). Returns each account's current and available balance as Plaid last reported it, with retrievedAt, the time GuardianEye last asked Plaid. Plaid's balances are cached and typically refreshed about once a day, so they can be older than retrievedAt: say so and never call them live. For a credit card, the balance is what is owed. Only accounts the signed-in person may see are returned."
        )
    ]
    public async Task<string> GetAccountBalances(string? person = null)
    {
        var (subject, caller) = await access.ResolveAsync(person, "get_account_balances");
        await using var db = await dbFactory.CreateDbContextAsync();
        var rows = await db
            .Accounts.AsNoTracking()
            .Where(a => a.SubjectId == subject.Id)
            .OrderBy(a => a.Name)
            .ToListAsync();
        await access.LogReadAsync(caller, subject.Id, "get_account_balances", rows.Count);
        return Ser(
            new
            {
                person = subject.Name,
                balanceNote = BalanceNote,
                creditReportFreshness = await CreditReportFreshnessAsync(
                    db,
                    subject.Id,
                    subject.Reach == Reach.All
                ),
                balances = rows.Select(a => new
                {
                    account = a.Name,
                    mask = a.Mask,
                    type = a.Type,
                    currentBalance = a.CurrentBalance,
                    availableBalance = a.AvailableBalance,
                    currency = a.IsoCurrencyCode,
                    retrievedAt = a.UpdatedAt,
                }),
            }
        );
    }

    [
        McpServerTool(Name = "get_transactions", ReadOnly = true),
        Description(
            "Use this for any question about a person's spending or deposits (person is a name or 'me'). Filters: accountId (from list_finance_accounts), from and to (yyyy-MM-dd, on the transaction date), text (matches the merchant or description). Newest first, current transactions only (removed or corrected ones are not returned). Amounts: positive is money out, negative is money in. Returns up to limit rows (default 50, max 200); say so when the result may be truncated. Only transactions the signed-in person may see are returned."
        )
    ]
    public async Task<string> GetTransactions(
        string? person = null,
        string? accountId = null,
        [Description("yyyy-MM-dd")] string? from = null,
        [Description("yyyy-MM-dd")] string? to = null,
        string? text = null,
        int limit = 50
    )
    {
        var (subject, caller) = await access.ResolveAsync(person, "get_transactions");
        var fromDate = ParseDate(from);
        var toDate = ParseDate(to);
        limit = Math.Clamp(limit, 1, 200);
        Guid? account = null;
        if (!string.IsNullOrWhiteSpace(accountId))
            account = Guid.TryParse(accountId, out var g)
                ? g
                : throw new ArgumentException(
                    "accountId must be an id from list_finance_accounts."
                );

        await using var db = await dbFactory.CreateDbContextAsync();
        var q = db.Transactions.AsNoTracking().Where(t => t.SubjectId == subject.Id && t.IsCurrent);
        if (account is { } a)
            q = q.Where(t => t.FinanceAccountId == a);
        if (fromDate is { } f)
            q = q.Where(t => t.Date >= f);
        if (toDate is { } e)
            q = q.Where(t => t.Date <= e);
        if (!string.IsNullOrWhiteSpace(text))
        {
            var pattern =
                $"%{text.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            q = q.Where(t =>
                EF.Functions.ILike(t.Name, pattern)
                || (t.MerchantName != null && EF.Functions.ILike(t.MerchantName, pattern))
            );
        }
        var rows = await q.OrderByDescending(t => t.Date)
            .ThenByDescending(t => t.IngestedAt)
            .Take(limit + 1)
            .ToListAsync();
        var truncated = rows.Count > limit;
        rows = rows.Take(limit).ToList();
        await access.LogReadAsync(caller, subject.Id, "get_transactions", rows.Count);
        return Ser(
            new
            {
                person = subject.Name,
                truncated,
                creditReportFreshness = await CreditReportFreshnessAsync(
                    db,
                    subject.Id,
                    subject.Reach == Reach.All
                ),
                transactions = rows.Select(t => new
                {
                    accountId = t.FinanceAccountId,
                    date = t.Date.ToString("yyyy-MM-dd"),
                    amount = t.Amount,
                    currency = t.IsoCurrencyCode,
                    merchant = t.MerchantName,
                    description = t.Name,
                    category = t.CategoryPrimary,
                    categoryDetail = t.CategoryDetailed,
                    pending = t.Pending,
                }),
            }
        );
    }

    [
        McpServerTool(Name = "sync_finance_item"),
        Description(
            "Use this to pull the latest transactions and balances now for a person's linked banks (person is a name or 'me'; institution optionally limits it to one bank). Banks also refresh on their own when Plaid reports new activity, so use this when data looks stale or the person asks to refresh. Reports how many transactions were added, changed and removed. Fails for a bank that needs a new sign-in: offer start_plaid_link."
        )
    ]
    public async Task<string> SyncFinanceItem(string? person = null, string? institution = null)
    {
        if (link is null)
            throw new InvalidOperationException("Syncing is not available on this server.");
        var results = await link.SyncPersonAsync(person, institution);
        return Ser(
            new
            {
                synced = results.Select(r => new
                {
                    institution = r.Institution,
                    added = r.Added,
                    modified = r.Modified,
                    removed = r.Removed,
                    status = r.Status,
                }),
            }
        );
    }

    [
        McpServerTool(Name = "start_plaid_link"),
        Description(
            "Use this to link a person's bank so their accounts and transactions refresh on their own, or to reconnect one that list_plaid_connections shows as needs-reconnect (pass that connection's itemId as reconnectItemId). person is a name or 'me'. Only the person themself, or a guardian of a child, can link. It returns a sign-in link and nothing secret: give the link to the person, who opens it on any device and signs in to their bank through Plaid, then sees a confirmation. The link works once and expires in about 10 minutes. You never see a bank password, token or secret. Afterwards list_plaid_connections shows the connection."
        )
    ]
    public async Task<string> StartPlaidLink(string? person = null, string? reconnectItemId = null)
    {
        if (link is null)
            throw new InvalidOperationException(
                "Linking a bank from chat is not set up on this server (see docs/operations.md)."
            );
        var (url, name, expires) = await link.StartAsync(person, reconnectItemId);
        return Ser(
            new
            {
                person = name,
                linkUrl = url,
                expiresAt = expires,
                note = "Give this link to the person. It works once and expires in about 10 minutes.",
            }
        );
    }

    [
        McpServerTool(Name = "start_credit_report_import"),
        Description(
            "Use this to import a manually obtained credit report for a person (person is a name or 'me'). Only the person or their active guardian may start an import. Returns a one-use upload link that expires in about 15 minutes; give it to the person, who opens it on any device, selects a text-based PDF from Equifax, Experian, or TransUnion, reviews the extracted text, and confirms or discards it. Guide them to the official AnnualCreditReport.com for free weekly reports; checking their own report is a soft inquiry and does not affect their credit score. GuardianEye never asks for bureau credentials or stores the uploaded PDF."
        )
    ]
    /// <summary>Starts a user-authorized credit-report upload and review flow.</summary>
    /// <param name="person">The person's name or <c>me</c>.</param>
    /// <returns>A one-use upload link and its expiration time.</returns>
    public async Task<string> StartCreditReportImport(string? person = null)
    {
        if (creditReportImport is null)
            throw new InvalidOperationException(
                "Credit-report imports are not configured on this server. Configure the Gateway public URL and restart the service."
            );
        var (url, name, expires) = await creditReportImport.StartAsync(person);
        return Ser(
            new
            {
                person = name,
                uploadUrl = url,
                expiresAt = expires,
                note = "The link is single-use, expires in about 15 minutes, and should only be given to the person or their guardian.",
            }
        );
    }

    [
        McpServerTool(Name = "list_credit_reports", ReadOnly = true),
        Description(
            "Use this to list a person's imported credit-report snapshots and check whether an in-context refresh reminder is due (person is a name or 'me'). Credit-report access requires the person, an active guardian, or a finance share that explicitly includes sensitive data. Remind them when the newest report is at least 90 days past its as-of date; uploading an old report does not reset freshness. Reports are bureau snapshots, not live servicer balances."
        )
    ]
    /// <summary>Lists a person's saved credit reports and 90-day freshness status.</summary>
    /// <param name="person">The person's name or <c>me</c>.</param>
    /// <returns>Report metadata and a context-specific refresh reminder.</returns>
    public async Task<string> ListCreditReports(string? person = null)
    {
        var (subject, caller) = await access.ResolveAsync(person, "list_credit_reports");
        await EnsureSensitiveReportAccessAsync(subject, caller, "list_credit_reports");
        await using var db = await dbFactory.CreateDbContextAsync();
        var reports = await db
            .CreditReports.AsNoTracking()
            .Where(report => report.SubjectId == subject.Id)
            .OrderByDescending(report => report.ReportDate)
            .ThenByDescending(report => report.ImportedAt)
            .ToListAsync();
        await access.LogReadAsync(caller, subject.Id, "list_credit_reports", reports.Count);
        var latest = reports.FirstOrDefault();
        var reminder = ReminderFor(latest);
        return Ser(
            new
            {
                person = subject.Name,
                reminder,
                reports = reports.Select(report => new
                {
                    id = report.Id,
                    bureau = report.Bureau,
                    reportDate = report.ReportDate.ToString("yyyy-MM-dd"),
                    importedAt = report.ImportedAt,
                    pageCount = report.PageCount,
                }),
            }
        );
    }

    [
        McpServerTool(Name = "get_credit_report_data", ReadOnly = true),
        Description(
            "Use this to retrieve one page of a person's reviewed credit-report text and its best-effort structured section fields (person is a name or 'me'; reportId comes from list_credit_reports; page is 1-based). Section categories and label/value pairs preserve source wording and may be incomplete; compare with the report. This is report-as-of data, not a current servicer balance."
        )
    ]
    /// <summary>Returns one page of reviewed text from a saved credit report.</summary>
    /// <param name="reportId">An id from <see cref="ListCreditReports">ListCreditReports</see>.</param>
    /// <param name="person">The person's name or <c>me</c>.</param>
    /// <param name="page">The 1-based report page to return.</param>
    /// <returns>Report provenance and the selected page of text.</returns>
    public async Task<string> GetCreditReportData(
        string reportId,
        string? person = null,
        int page = 1
    )
    {
        var (subject, caller) = await access.ResolveAsync(person, "get_credit_report_data");
        await EnsureSensitiveReportAccessAsync(subject, caller, "get_credit_report_data");
        var id = ParseReportId(reportId);
        await using var db = await dbFactory.CreateDbContextAsync();
        var report = await db
            .CreditReports.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == id && item.SubjectId == subject.Id);
        if (report is null)
            throw new ArgumentException(
                "That report was not found for this person. Use list_credit_reports to choose a report id."
            );
        var pages = DeserializePages(report);
        if (page < 1 || page > pages.Count)
            throw new ArgumentOutOfRangeException(
                nameof(page),
                $"Page must be between 1 and {pages.Count}; use list_credit_reports to see the report's page count."
            );
        var sections = DeserializeSections(report)
            .Where(section => section.PageNumber == page)
            .ToArray();
        await access.LogReadAsync(caller, subject.Id, "get_credit_report_data", 1);
        return Ser(
            new
            {
                person = subject.Name,
                reportId = report.Id,
                report.Bureau,
                reportDate = report.ReportDate.ToString("yyyy-MM-dd"),
                page,
                pageCount = pages.Count,
                structuredSections = sections,
                reportText = pages[page - 1],
            }
        );
    }

    [
        McpServerTool(Name = "search_credit_report_data", ReadOnly = true),
        Description(
            "Use this to find text within a person's reviewed credit report (person is a name or 'me'; reportId comes from list_credit_reports; query is a phrase such as a creditor or account status). Returns matching lines and structured fields with page numbers. Section categories and label/value pairs preserve source wording and may be incomplete; use get_credit_report_data to inspect a full page."
        )
    ]
    /// <summary>Searches a saved report for matching extracted text lines.</summary>
    /// <param name="reportId">An id from <see cref="ListCreditReports">ListCreditReports</see>.</param>
    /// <param name="query">A phrase of 1 to 100 characters.</param>
    /// <param name="person">The person's name or <c>me</c>.</param>
    /// <param name="limit">The maximum number of matching lines, from 1 to 50.</param>
    /// <returns>Matching text lines with their page numbers.</returns>
    public async Task<string> SearchCreditReportData(
        string reportId,
        string query,
        string? person = null,
        int limit = 20
    )
    {
        if (string.IsNullOrWhiteSpace(query) || query.Trim().Length > 100)
            throw new ArgumentException(
                "Enter a search phrase between 1 and 100 characters.",
                nameof(query)
            );
        var (subject, caller) = await access.ResolveAsync(person, "search_credit_report_data");
        await EnsureSensitiveReportAccessAsync(subject, caller, "search_credit_report_data");
        var id = ParseReportId(reportId);
        limit = Math.Clamp(limit, 1, 50);
        await using var db = await dbFactory.CreateDbContextAsync();
        var report = await db
            .CreditReports.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == id && item.SubjectId == subject.Id);
        if (report is null)
            throw new ArgumentException(
                "That report was not found for this person. Use list_credit_reports to choose a report id."
            );
        var matches = DeserializePages(report)
            .SelectMany(
                (text, index) =>
                    text.Split('\n')
                        .Where(line =>
                            line.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)
                        )
                        .Select(line => new { page = index + 1, text = line.Trim() })
            )
            .Take(limit)
            .ToList();
        var structuredMatches = DeserializeSections(report)
            .Where(section =>
                section.Fields.Any(field =>
                    field.Label.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)
                    || field.Value.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)
                )
            )
            .Select(section => new
            {
                section.Category,
                section.Heading,
                section.PageNumber,
                fields = section.Fields.Where(field =>
                    field.Label.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)
                    || field.Value.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)
                ),
            })
            .Take(limit)
            .ToList();
        await access.LogReadAsync(caller, subject.Id, "search_credit_report_data", matches.Count);
        return Ser(
            new
            {
                person = subject.Name,
                reportId = report.Id,
                report.Bureau,
                reportDate = report.ReportDate.ToString("yyyy-MM-dd"),
                query = query.Trim(),
                matches,
                structuredMatches,
            }
        );
    }

    [
        McpServerTool(Name = "delete_credit_report"),
        Description(
            "Use this to permanently delete one imported credit report and all of its extracted text (reportId comes from list_credit_reports; person is a name or 'me'). Only the person or their active guardian can delete it. The original PDF is never retained."
        )
    ]
    /// <summary>Deletes an imported report and all of its extracted text.</summary>
    /// <param name="reportId">An id from <see cref="ListCreditReports">ListCreditReports</see>.</param>
    /// <param name="person">The person's name or <c>me</c>.</param>
    /// <returns>A deletion confirmation.</returns>
    public async Task<string> DeleteCreditReport(string reportId, string? person = null)
    {
        if (creditReportImport is null)
            throw new InvalidOperationException(
                "Credit-report deletion is not configured on this server. Configure the Gateway public URL and restart the service."
            );
        var name = await creditReportImport.DeleteAsync(person, reportId);
        return Ser(new { person = name, deleted = true });
    }

    private static Guid ParseReportId(string reportId) =>
        Guid.TryParse(reportId, out var id)
            ? id
            : throw new ArgumentException(
                "reportId must be an id returned by list_credit_reports.",
                nameof(reportId)
            );

    private static IReadOnlyList<string> DeserializePages(CreditReport report)
    {
        var pages = JsonSerializer.Deserialize<string[]>(report.ExtractedPages, Json);
        if (pages is null || pages.Length != report.PageCount || pages.Any(page => page is null))
            throw new InvalidOperationException(
                $"Stored credit report {report.Id} has invalid extracted page data."
            );
        return pages;
    }

    private static IReadOnlyList<CreditReportSection> DeserializeSections(CreditReport report)
    {
        var sections = JsonSerializer.Deserialize<CreditReportSection[]>(
            report.StructuredSections,
            Json
        );
        if (
            sections is null
            || sections.Any(section =>
                section is null
                || section.PageNumber < 1
                || section.PageNumber > report.PageCount
                || section.Fields is null
                || section.Fields.Any(field => field is null)
            )
        )
            throw new InvalidOperationException(
                $"Stored credit report {report.Id} has invalid structured section data."
            );
        return sections;
    }

    private static object ReminderFor(CreditReport? latest)
    {
        if (latest is null)
            return new
            {
                due = false,
                reportDate = (string?)null,
                message = "No imported credit report is on file.",
            };

        var ageDays =
            DateOnly.FromDateTime(DateTime.UtcNow).DayNumber - latest.ReportDate.DayNumber;
        var due = ageDays >= 90;
        return new
        {
            due,
            reportDate = latest.ReportDate.ToString("yyyy-MM-dd"),
            ageDays,
            message = due
                ? "This report is at least 90 days old. Remind the person in context to obtain an updated report from AnnualCreditReport.com and upload it."
                : "No report refresh reminder is due yet.",
        };
    }

    private async Task EnsureSensitiveReportAccessAsync(
        AccessibleSubject subject,
        Caller caller,
        string tool
    )
    {
        if (subject.Reach == Reach.All)
            return;
        await access.LogAsync(caller, subject.Id, tool, "denied", 0);
        throw new UnauthorizedAccessException(
            "Credit reports contain sensitive personal data. Access requires the person, an active guardian, or a finance share that explicitly includes sensitive data."
        );
    }

    private static async Task<object> CreditReportFreshnessAsync(
        FinanceDbContext db,
        Guid subjectId,
        bool canSeeReports
    )
    {
        if (!canSeeReports)
            return new
            {
                available = false,
                due = false,
                message = "Credit-report freshness is not included in this finance share.",
            };
        var latest = await db
            .CreditReports.AsNoTracking()
            .Where(report => report.SubjectId == subjectId)
            .OrderByDescending(report => report.ReportDate)
            .ThenByDescending(report => report.ImportedAt)
            .FirstOrDefaultAsync();
        return ReminderFor(latest);
    }
}
