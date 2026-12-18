using System.ComponentModel;
using System.Text.Json;
using GuardianEye.Core.Auditing;
using GuardianEye.Core.Tools;
using GuardianEye.Lens.Finance.Models;
using GuardianEye.Lens.Finance.Services;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;

namespace GuardianEye.Lens.Finance.Tools;

/// <summary>Shows reviewed liability figures and records a person's explicit match decisions.</summary>
/// <param name="dbFactory">The Finance Lens context factory.</param>
/// <param name="access">The Finance access policy.</param>
/// <param name="ledger">The ledger for confirmed report observations.</param>
[McpServerToolType]
public sealed class LiabilityTools(
    IDbContextFactory<FinanceDbContext> dbFactory,
    AccessService access,
    LiabilityLedger ledger
)
{
    private const string ListTool = "list_liabilities";
    private const string HistoryTool = "get_liability_history";
    private const string ResolveTool = "resolve_liability_match";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Lists liabilities and account observations that need a match decision.</summary>
    /// <param name="person">A person from list_finance_shares or me.</param>
    /// <returns>Latest reported values, provenance, pending matches and report freshness.</returns>
    [
        McpServerTool(Name = ListTool, ReadOnly = true),
        Description(
            "List a person's liabilities from reviewed credit reports and any observations requiring a match decision. Use list_finance_shares or 'me'. Present each figure with the report date and age. A null field is unavailable. Remind the person when the latest report is at least 90 days old."
        )
    ]
    public Task<string> ListAsync(string? person = null) =>
        ToolErrors.RunAsync(ListTool, async () =>
        {
            var (subject, caller) = await access.ResolveAsync(person, ListTool);
            await access.RequireSensitiveReportAccessAsync(subject, caller, ListTool);
            await using var db = await dbFactory.CreateDbContextAsync();
            await ledger.EnsureIndexedAsync(db, subject.Id);

            var history = await History(db, subject.Id).ToListAsync();
            var known = history.Where(entry => entry.Observation.LiabilityId.HasValue).ToList();
            var knownRows = known.Select(entry => entry.Observation).ToList();
            var liabilities = known
                .DistinctBy(entry => entry.Observation.LiabilityId)
                .Select(entry => View(entry))
                .ToList();
            var pending = history
                .Where(entry => !entry.Observation.LiabilityId.HasValue)
                .Select(entry => new
                {
                    observationId = entry.Observation.Id,
                    reported = View(entry),
                    candidateLiabilityIds = LiabilityLedger
                        .Candidates(entry.Observation, knownRows)
                        .Select(candidate => candidate.Id),
                })
                .ToList();
            var latest = await CreditReportFreshness.LatestDateAsync(db, subject.Id);
            await access.LogAsync(
                caller,
                subject.Id,
                ListTool,
                "allowed",
                liabilities.Count + pending.Count
            );

            return JsonSerializer.Serialize(
                new
                {
                    person = subject.Name,
                    reminder = CreditReportFreshness.ReminderFor(latest),
                    note = "Figures come from reviewed reports as of the stated report dates. Null values were unavailable.",
                    liabilities,
                    pending,
                },
                Json
            );
        });

    /// <summary>Retrieves dated observations for one liability.</summary>
    /// <param name="liabilityId">A liability ID returned by list_liabilities.</param>
    /// <param name="person">A person from list_finance_shares or me.</param>
    /// <returns>Newest-first observations with report provenance and freshness.</returns>
    [
        McpServerTool(Name = HistoryTool, ReadOnly = true),
        Description(
            "Show one liability's dated history using a liability ID from list_liabilities. Show the bureau, report date, and age for amounts. Null fields were unavailable and balances must be presented as report snapshots."
        )
    ]
    public Task<string> HistoryAsync(string liabilityId, string? person = null) =>
        ToolErrors.RunAsync(HistoryTool, async () =>
        {
            var (subject, caller) = await access.ResolveAsync(person, HistoryTool);
            await access.RequireSensitiveReportAccessAsync(subject, caller, HistoryTool);
            await using var db = await dbFactory.CreateDbContextAsync();
            await ledger.EnsureIndexedAsync(db, subject.Id);
            var id = ParseId(liabilityId, "liabilityId");
            var observations = await History(db, subject.Id, id).ToListAsync();
            if (observations.Count == 0)
            {
                await access.LogAsync(caller, subject.Id, HistoryTool, "denied", 0);
                throw new ToolException(
                    "This liability is unavailable for the selected person. Choose a liability ID from list_liabilities and retry."
                );
            }
            var latest = await CreditReportFreshness.LatestDateAsync(db, subject.Id);
            await access.LogAsync(caller, subject.Id, HistoryTool, "allowed", observations.Count);

            return JsonSerializer.Serialize(
                new
                {
                    person = subject.Name,
                    liabilityId = id,
                    reminder = CreditReportFreshness.ReminderFor(latest),
                    observations = observations.Select(entry => View(entry)),
                },
                Json
            );
        });

    /// <summary>Associates an ambiguous observation with an existing candidate or a separate liability.</summary>
    /// <param name="observationId">A pending observation ID returned by list_liabilities.</param>
    /// <param name="liabilityId">A candidate ID from list_liabilities, or the explicit value <c>new</c>.</param>
    /// <param name="person">The person whose observation is being resolved.</param>
    /// <returns>The resulting liability ID.</returns>
    [
        McpServerTool(Name = ResolveTool),
        Description(
            "Record an explicit liability match decision from the person or an active guardian. Read list_liabilities first. Ask them to choose a candidate liability ID or explicitly confirm that this is a separate account. Pass 'new' only for a confirmed separate account. This only changes how reviewed observations are grouped."
        )
    ]
    public Task<string> ResolveAsync(
        string observationId,
        string liabilityId,
        string? person = null
    ) => ToolErrors.RunAsync(ResolveTool, async () =>
        {
            var (subject, caller) = await access.ResolveAsync(person, ResolveTool);
            if (
                caller.PersonId is not { } callerId
                || !await access.CanManageAsync(callerId, subject.Id)
            )
            {
                await access.LogAsync(caller, subject.Id, ResolveTool, "denied", 0);
                throw new ToolException(
                    "Only the person or their active guardian can resolve a liability match. Ask them to review the observation in list_liabilities."
                );
            }

            var observationKey = ParseId(observationId, "observationId");
            Guid? target = liabilityId == "new" ? null : ParseId(liabilityId, "liabilityId");
            await using var db = await dbFactory.CreateDbContextAsync();
            await using var transaction = await LiabilityLedger.BeginSubjectWriteAsync(
                db,
                subject.Id
            );
            var observation = await db.LiabilityObservations.SingleOrDefaultAsync(row =>
                row.SubjectId == subject.Id && row.Id == observationKey
            )
                ?? throw new ToolException(
                    "This observation is unavailable for the selected person. Refresh list_liabilities and choose a pending observation ID."
                );

            if (observation.LiabilityId is { } resolved)
            {
                if (target is not null && target != resolved)
                    throw new ToolException(
                        "This observation already has a match. Refresh list_liabilities to see its current liability."
                    );
                return JsonSerializer.Serialize(new { liabilityId = resolved }, Json);
            }

            if (target is { } chosen)
            {
                var history = await db
                    .LiabilityObservations.AsNoTracking()
                    .Where(row => row.SubjectId == subject.Id && row.LiabilityId.HasValue)
                    .ToListAsync();
                if (
                    !LiabilityLedger
                        .Candidates(observation, history)
                        .Any(candidate => candidate.Id == chosen)
                )
                    throw new ToolException(
                        "The selected liability is no longer a candidate for this observation. Refresh list_liabilities and choose a current candidate or confirm a separate account."
                    );
            }

            observation.LiabilityId = target ?? LiabilityLedger.Create(db, observation);
            db.ChangeLog.Add(
                new FinanceChangeLogEntry
                {
                    Action = "resolve_match",
                    Kind = "liability",
                    RecordId = observation.Id,
                    SubjectId = subject.Id,
                    Actor = caller.Login,
                    Origin = AuditContext.Current.Origin,
                    RequestId = AuditContext.Current.RequestId,
                }
            );
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            await access.LogAsync(caller, subject.Id, ResolveTool, "allowed", 1);
            return JsonSerializer.Serialize(new { liabilityId = observation.LiabilityId }, Json);
        });

    private static IQueryable<HistoryEntry> History(
        FinanceDbContext db,
        Guid subjectId,
        Guid? liabilityId = null
    ) =>
        db
            .LiabilityObservations.AsNoTracking()
            .Where(row =>
                row.SubjectId == subjectId
                && (liabilityId == null || row.LiabilityId == liabilityId)
            )
            .OrderByDescending(row => row.Report.ReportDate)
            .ThenByDescending(row => row.Report.ImportedAt)
            .ThenBy(row => row.CreditReportId)
            .ThenBy(row => row.SourcePosition)
            .Select(row => new HistoryEntry(
                row,
                row.Report.Bureau,
                row.Report.ReportDate,
                row.Report.ImportedAt
            ));

    private static object View(HistoryEntry entry)
    {
        var row = entry.Observation;
        var value = row.Values;
        return new
        {
            liabilityId = row.LiabilityId,
            value.Creditor,
            maskedAccount = value.AccountEnding is null ? null : "…" + value.AccountEnding,
            value.Type,
            value.Status,
            value.Balance,
            value.OriginalAmount,
            value.CreditLimit,
            value.ScheduledPayment,
            value.PastDueAmount,
            value.InterestRate,
            value.RepaymentPlan,
            value.NextDueDate,
            source = new
            {
                snapshotId = row.CreditReportId,
                entry.Bureau,
                entry.ReportDate,
                ageDays = CreditReportFreshness.AgeDays(entry.ReportDate),
                entry.ImportedAt,
            },
        };
    }

    private static Guid ParseId(string id, string argument) =>
        Guid.TryParse(id, out var parsed)
            ? parsed
            : throw new ToolException(
                $"{argument} is not a valid ID. Copy the ID from list_liabilities and retry."
            );

    private sealed record HistoryEntry(
        LiabilityObservation Observation,
        string Bureau,
        DateOnly ReportDate,
        DateTimeOffset ImportedAt
    );
}
