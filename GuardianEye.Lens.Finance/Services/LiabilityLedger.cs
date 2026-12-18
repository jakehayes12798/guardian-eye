using System.Data;
using GuardianEye.Lens.Finance.Interfaces;
using GuardianEye.Lens.Finance.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace GuardianEye.Lens.Finance.Services;

/// <summary>Maintains the liability history derived from confirmed credit reports.</summary>
/// <param name="source">The adapter for reviewed credit reports.</param>
public sealed class LiabilityLedger(ILiabilitySource<CreditReport> source)
{
    internal static async Task<IDbContextTransaction> BeginSubjectWriteAsync(
        FinanceDbContext db,
        Guid subjectId
    )
    {
        var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        try
        {
            var key = $"guardianeye:finance:liabilities:{subjectId}";
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))"
            );
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    internal async Task IndexOlderReportsAsync(FinanceDbContext db, Guid subjectId)
    {
        var reports = await db
            .CreditReports.Where(report =>
                report.SubjectId == subjectId && !report.LiabilitiesIndexed
            )
            .OrderBy(report => report.ReportDate)
            .ThenBy(report => report.ImportedAt)
            .ThenBy(report => report.Id)
            .ToListAsync();
        foreach (var report in reports)
        {
            await AddReportAsync(db, report);
            await db.SaveChangesAsync();
        }
    }

    internal async Task EnsureIndexedAsync(FinanceDbContext db, Guid subjectId)
    {
        if (
            !await db.CreditReports.AnyAsync(report =>
                report.SubjectId == subjectId && !report.LiabilitiesIndexed
            )
        )
            return;

        await using var transaction = await BeginSubjectWriteAsync(db, subjectId);
        await IndexOlderReportsAsync(db, subjectId);
        await transaction.CommitAsync();
    }

    internal async Task AddReportAsync(FinanceDbContext db, CreditReport report)
    {
        var accounts = source.Read(report);
        if (accounts.Count > 0)
        {
            var known = await db
                .LiabilityObservations.AsNoTracking()
                .Where(row => row.SubjectId == report.SubjectId && row.LiabilityId.HasValue)
                .ToListAsync();
            var rows = accounts
                .Select(
                    (values, index) =>
                        new LiabilityObservation
                        {
                            HouseholdId = report.HouseholdId,
                            SubjectId = report.SubjectId,
                            CreditReportId = report.Id,
                            SourcePosition = index,
                            CreditorKey = NormalizeCreditor(values.Creditor),
                            Values = values,
                        }
                )
                .ToList();
            var candidates = rows.Select(row => Candidates(row, known)).ToArray();
            var mentions = candidates
                .SelectMany(group => group.Select(candidate => candidate.Id))
                .GroupBy(id => id)
                .ToDictionary(group => group.Key, group => group.Count());

            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                var matches = candidates[index];
                if (matches.Count == 0)
                    row.LiabilityId = Create(db, row);
                else if (matches is [var only] && only.Exact && mentions[only.Id] == 1)
                    row.LiabilityId = only.Id;
                db.LiabilityObservations.Add(row);
            }
        }

        report.LiabilitiesIndexed = true;
    }

    internal static IReadOnlyList<(Guid Id, bool Exact)> Candidates(
        LiabilityObservation incoming,
        IReadOnlyList<LiabilityObservation> history
    )
    {
        var alreadyObserved = history
            .Where(row => row.CreditReportId == incoming.CreditReportId)
            .Select(row => row.LiabilityId)
            .ToHashSet();
        var ending = incoming.Values.AccountEnding;
        return history
            .Where(row =>
                row.LiabilityId.HasValue
                && row.CreditorKey == incoming.CreditorKey
                && !alreadyObserved.Contains(row.LiabilityId)
            )
            .GroupBy(row => row.LiabilityId!.Value)
            .Select(group =>
            {
                var suffixes = group
                    .Select(row => row.Values.AccountEnding)
                    .OfType<string>()
                    .ToHashSet(StringComparer.Ordinal);
                return (
                    Id: group.Key,
                    Exact: ending is not null && suffixes.Contains(ending),
                    Possible: ending is null || suffixes.Count == 0
                );
            })
            .Where(match => match.Exact || match.Possible)
            .Select(match => (match.Id, match.Exact))
            .ToList();
    }

    internal static Guid Create(FinanceDbContext db, LiabilityObservation observation)
    {
        var liability = new Liability
        {
            HouseholdId = observation.HouseholdId,
            SubjectId = observation.SubjectId,
        };
        db.Liabilities.Add(liability);
        return liability.Id;
    }

    private static string NormalizeCreditor(string creditor) =>
        string.Join(' ', creditor.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .ToUpperInvariant();
}
