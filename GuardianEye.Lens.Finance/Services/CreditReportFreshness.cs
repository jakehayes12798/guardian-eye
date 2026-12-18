using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Lens.Finance.Services;

internal static class CreditReportFreshness
{
    internal static Task<DateOnly?> LatestDateAsync(FinanceDbContext db, Guid subjectId) =>
        db
            .CreditReports.AsNoTracking()
            .Where(report => report.SubjectId == subjectId)
            .OrderByDescending(report => report.ReportDate)
            .ThenByDescending(report => report.ImportedAt)
            .Select(report => (DateOnly?)report.ReportDate)
            .FirstOrDefaultAsync();

    internal static int AgeDays(DateOnly date) =>
        DateOnly.FromDateTime(DateTime.UtcNow).DayNumber - date.DayNumber;

    internal static object ReminderFor(DateOnly? latest)
    {
        if (latest is null)
            return new
            {
                due = false,
                reportDate = (string?)null,
                message = "No imported credit report is on file.",
            };

        var ageDays = AgeDays(latest.Value);
        var due = ageDays >= 90;
        return new
        {
            due,
            reportDate = latest.Value.ToString("yyyy-MM-dd"),
            ageDays,
            message = due
                ? "This report is at least 90 days old. Remind the person in context to obtain an updated report from AnnualCreditReport.com and upload it."
                : "No report refresh reminder is due yet.",
        };
    }
}
