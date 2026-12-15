using System.ComponentModel;
using System.Text.Json;
using GuardianEye.Core.Auditing;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Lens.Health.Tools;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;
using Npgsql;

namespace GuardianEye.Gateway;

/// <summary>Controls the member's own foreground reminder monitor. No third-party actions are available.</summary>
[McpServerToolType]
public sealed class MonitorTools(
    IDbContextFactory<CoreDbContext> factory,
    IHttpContextAccessor http,
    HealthTools health,
    TimeProvider clock
)
{
    private sealed record Entry(
        Guid Version,
        string State,
        string Operation,
        int IntervalDays,
        DateTimeOffset At,
        DateTimeOffset? LastCheck
    );

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private static IQueryable<Entry> History(CoreDbContext db, MobileSession owner) =>
        db.Database.SqlQuery<Entry>(
            $"""
            SELECT "Version","State","Operation","IntervalDays","At","LastCheck"
            FROM core.monitor_event WHERE "AccountId"={owner.AccountId} AND "PersonId"={owner.PersonId}
            ORDER BY "Sequence" DESC LIMIT 20
            """
        );

    /// <summary>Shows the exact scope and recent decisions for this member.</summary>
    [
        McpServerTool(Name = "get_mobile_authority", ReadOnly = true),
        Description("Show your personal reminder monitor, pending consent and action history.")
    ]
    public Task<string> Inspect(CancellationToken ct) =>
        ToolErrors.RunAsync("get_mobile_authority", async () =>
        {
            var caller = MobileSession.Require(http.HttpContext);
            await using var db = await factory.CreateDbContextAsync(ct);
            if (
                !await db.PersonAccounts.AnyAsync(
                    a =>
                        a.Id == caller.AccountId
                        && a.PersonId == caller.PersonId
                        && a.Login == AuditContext.Current.Actor,
                    ct
                )
            )
                throw new UnauthorizedAccessException(
                    "The mobile login link changed. Sign in again before inspecting automation."
                );
            var history = await History(db, caller).ToListAsync(ct);
            var latest = history.FirstOrDefault();
            return JsonSerializer.Serialize(
                new
                {
                    scope = "Health · my opted-in care reminders due today (UTC) or overdue",
                    trigger = "When I open Home. Only show a count here. No messages or record changes.",
                    version = latest?.Version ?? Guid.Empty,
                    state = latest?.State ?? "off",
                    intervalDays = latest?.IntervalDays,
                    expiresAt = latest?.State == "pending"
                        ? latest.At + Lifetime
                        : (DateTimeOffset?)null,
                    history = history.Select(e => new
                    {
                        e.Operation,
                        e.At,
                        e.IntervalDays,
                        reference = e.Operation == "check failed" ? e.Version.ToString("N") : null,
                    }),
                },
                Json
            );
        });

    /// <summary>Applies an explicit decision to a specific version of the personal monitor.</summary>
    [
        McpServerTool(Name = "change_mobile_monitor"),
        Description(
            "Prepare a daily or weekly reminder check, approve or deny that pending version, pause, revoke, or emergency-stop all foreground monitors on your own login."
        )
    ]
    public Task<string> Change(string operation, Guid version, CancellationToken ct) =>
        ToolErrors.RunAsync("change_mobile_monitor", () => Apply(operation, version, false, ct));

    /// <summary>Checks only the signed-in member's own opted-in reminders when due under current consent.</summary>
    [
        McpServerTool(Name = "run_mobile_monitor"),
        Description(
            "Run the foreground reminder monitor only if the signed-in member has approved it and the interval elapsed."
        )
    ]
    public Task<string> Check(CancellationToken ct) =>
        ToolErrors.RunAsync("run_mobile_monitor", () => Apply("check", null, true, ct));

    private async Task<string> Apply(
        string operation,
        Guid? version,
        bool check,
        CancellationToken ct
    )
    {
        var caller = MobileSession.Require(http.HttpContext);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serialize consent and checks across all devices. Never accept a person from the client.
        var accounts = await db
            .PersonAccounts.FromSql(
                $"""
                SELECT * FROM core.person_account
                WHERE "Id"={caller.AccountId} AND "PersonId"={caller.PersonId} AND "Login"={AuditContext.Current.Actor}
                FOR UPDATE
                """
            )
            .AsNoTracking()
            .ToListAsync(ct);
        var account = accounts.SingleOrDefault()
            ?? throw new UnauthorizedAccessException(
                "The mobile login link changed. Sign in again before managing automation."
            );
        var previous = (await History(db, caller).ToListAsync(ct)).FirstOrDefault();
        var now = clock.GetUtcNow();
        var state = previous?.State ?? "off";
        var last = previous?.LastCheck;
        var days = previous?.IntervalDays ?? 1;
        int? due = null;
        string? failure = null;
        var next = Guid.NewGuid();
        if (check)
        {
            if (state != "active" || (last is { } at && now < at.AddDays(days)))
                return "[]";
            try
            {
                due = await health.CountPersonalRemindersDue(
                    caller.PersonId,
                    DateOnly.FromDateTime(now.UtcDateTime)
                );
                last = now;
                operation = "checked";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var fault = ex.GetBaseException();
                failure = fault switch
                {
                    PostgresException pg => "database-" + pg.SqlState,
                    NpgsqlException => "database-connection",
                    JsonException => "invalid-source-json",
                    UnauthorizedAccessException => "health-access-denied",
                    _ => "source-" + fault.GetType().Name,
                };
                Serilog.Log.Warning(
                    "Personal reminder check paused. Reference {Reference}, reason {Reason}, gateway audit request {RequestId}. Check Health access and reminder sources before reapproval.",
                    next.ToString("N"),
                    failure,
                    AuditContext.Current.RequestId
                );
                // No automatic retry on ambiguous results. Require the owner to review the failure.
                state = "paused";
                operation = "check failed";
            }
        }
        else
        {
            if (operation != "emergency" && version != (previous?.Version ?? Guid.Empty))
                throw new ToolException(
                    "Consent changed on another device. Refresh the authority center before deciding."
                );
            state = operation switch
            {
                "daily" or "weekly" when state != "active" => "pending",
                "approve"
                    when state == "pending"
                        && now >= previous!.At
                        && now < previous.At + Lifetime => "active",
                "deny" when state == "pending" => "revoked",
                "pause" when state == "active" => "paused",
                "revoke" when state is "active" or "paused" or "pending" or "emergency" =>
                    "revoked",
                "emergency" => "emergency",
                _ => throw new ToolException(
                    "The requested transition is invalid or the approval expired. Refresh and prepare a new proposal."
                ),
            };
            if (operation is "daily" or "weekly")
                days = operation == "daily" ? 1 : 7;
        }
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO core.monitor_event ("Version","HouseholdId","PersonId","AccountId","SessionId","State","Operation","IntervalDays","At","LastCheck")
            VALUES ({next},{account.HouseholdId},{account.PersonId},{account.Id},{caller.Id},{state},{operation},{days},{now},{last})
            """,
            ct
        );
        await transaction.CommitAsync(ct);
        return check
            ? JsonSerializer.Serialize(
                new[]
                {
                    new
                    {
                        due,
                        state,
                        reference = failure is null ? null : next.ToString("N"),
                    },
                },
                Json
            )
            : JsonSerializer.Serialize(new { version = next, state }, Json);
    }
}
