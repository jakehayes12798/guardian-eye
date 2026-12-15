using System.ComponentModel;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;

namespace GuardianEye.Gateway;

/// <summary>Identifies the native session by a signed claim, never a client-supplied device ID.</summary>
public sealed record MobileSession(Guid AccountId, Guid PersonId, Guid Id)
{
    internal static MobileSession Require(HttpContext? context) =>
        context?.Features.Get<MobileSession>()
        ?? throw new UnauthorizedAccessException(
            "Mobile controls require an active native session. Sign in again on the phone."
        );

    /// <summary>Registers a new session or checks the current revocation state on every request.</summary>
    public static async Task<MobileSession?> CheckAsync(
        CoreDbContext db,
        ClaimsPrincipal principal,
        string claim,
        string? platform,
        CancellationToken ct,
        Action<string>? reject = null
    )
    {
        var sid = principal.FindFirstValue(claim);
        var issuer = principal.FindFirstValue("iss");
        var subject = principal.FindFirstValue("sub");
        if (
            string.IsNullOrWhiteSpace(sid)
            || string.IsNullOrWhiteSpace(issuer)
            || string.IsNullOrWhiteSpace(subject)
        )
        {
            reject?.Invoke(
                string.IsNullOrWhiteSpace(sid)
                    ? "missing-session-claim"
                    : "missing-issuer-or-subject"
            );
            return null;
        }
        var login = $"{issuer}|{subject}";
        var account = await db
            .PersonAccounts.AsNoTracking()
            .SingleOrDefaultAsync(a => a.Login == login, ct);
        if (account is null)
        {
            reject?.Invoke("unlinked-login");
            return null;
        }
        var loginHash = SHA256.HashData(Encoding.UTF8.GetBytes(login));
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sid)));
        var os = platform switch
        {
            "android" => "Android",
            "ios" => "iOS",
            _ => "Mobile",
        };
        var id = Guid.NewGuid();
        // A concurrent first launch creates only one row. Revoked rows remain tombstones.
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO core.mobile_session ("Id","HouseholdId","PersonId","AccountId","LoginHash","SessionHash","Platform","Label","LastSeen")
            VALUES ({id},{account.HouseholdId},{account.PersonId},{account.Id},{loginHash},{digest},{os},{os},now())
            ON CONFLICT ("LoginHash","SessionHash") DO UPDATE SET "LastSeen"=now()
            WHERE mobile_session."AccountId"=EXCLUDED."AccountId" AND mobile_session."RevokedAt" IS NULL AND mobile_session."PersonId"=EXCLUDED."PersonId"
              AND mobile_session."LastSeen" < now() - interval '1 minute'
            """,
            ct
        );
        var current = await db
            .Database.SqlQuery<Guid>(
                $"""
                SELECT "Id" AS "Value" FROM core.mobile_session
                WHERE "AccountId"={account.Id} AND "PersonId"={account.PersonId} AND "SessionHash"={digest} AND "RevokedAt" IS NULL
                """
            )
            .SingleOrDefaultAsync(ct);
        if (current == Guid.Empty)
            reject?.Invoke("revoked-or-relinked-session");
        return current == Guid.Empty
            ? null
            : new MobileSession(account.Id, account.PersonId, current);
    }
}

/// <summary>Member-owned registrations for the authenticated mobile client.</summary>
[McpServerToolType]
public sealed class MobileDevices(
    IDbContextFactory<CoreDbContext> factory,
    IHttpContextAccessor http
)
{
    internal static bool Available(HttpContext? context, string name) =>
        name
            is not (
                "list_mobile_devices"
                or "rename_mobile_device"
                or "revoke_mobile_device"
                or "get_mobile_authority"
                or "change_mobile_monitor"
                or "run_mobile_monitor"
            )
        || context?.Features.Get<MobileSession>() is not null;

    private MobileSession Session => MobileSession.Require(http.HttpContext);

    /// <summary>Returns only this login's active sessions and their last contact.</summary>
    [
        McpServerTool(Name = "list_mobile_devices", ReadOnly = true),
        Description("List the current member's active mobile sessions and last contact times.")
    ]
    public Task<string> ListDevices(CancellationToken ct) =>
        ToolErrors.RunAsync("list_mobile_devices", async () =>
        {
            var caller = Session;
            await using var db = await factory.CreateDbContextAsync(ct);
            var devices = await db
                .Database.SqlQuery<Device>(
                    $"""
                    SELECT "Id","Label","Platform","LastSeen" FROM core.mobile_session
                    WHERE "AccountId"={caller.AccountId} AND "PersonId"={caller.PersonId} AND "RevokedAt" IS NULL
                    ORDER BY "LastSeen" DESC
                    """
                )
                .ToListAsync(ct);
            return JsonSerializer.Serialize(
                devices.Select(d => new
                {
                    id = d.Id,
                    label = d.Label,
                    platform = d.Platform,
                    lastSeen = d.LastSeen,
                    current = d.Id == caller.Id,
                })
            );
        });

    private sealed record Device(Guid Id, string Label, string Platform, DateTimeOffset LastSeen);

    /// <summary>Changes the display label of a registration owned by this login.</summary>
    [
        McpServerTool(Name = "rename_mobile_device"),
        Description(
            "Rename a mobile session identified by list_mobile_devices. Use a short non-personal label."
        )
    ]
    public Task<string> RenameDevice(Guid id, string label, CancellationToken ct) =>
        ToolErrors.RunAsync("rename_mobile_device", async () =>
        {
            var caller = Session;
            if (string.IsNullOrWhiteSpace(label) || label.Length > 48 || label.Any(char.IsControl))
                throw new ArgumentException(
                    "Device label is empty, longer than 48 characters or contains control characters. Enter a short single-line name."
                );
            await using var db = await factory.CreateDbContextAsync(ct);
            var changed = await db.Database.ExecuteSqlAsync(
                $"""
                UPDATE core.mobile_session SET "Label"={label.Trim()}
                WHERE "Id"={id} AND "PersonId"={caller.PersonId} AND "AccountId"={caller.AccountId} AND "RevokedAt" IS NULL
                """,
                ct
            );
            return Result(id, changed);
        });

    /// <summary>Blocks subsequent gateway requests carrying this specific signed session.</summary>
    [
        McpServerTool(Name = "revoke_mobile_device", Destructive = true),
        Description(
            "Disconnect one of your active mobile sessions. Confirm the exact device before revoking it."
        )
    ]
    public Task<string> RevokeDevice(Guid id, CancellationToken ct) =>
        ToolErrors.RunAsync("revoke_mobile_device", async () =>
        {
            var caller = Session;
            await using var db = await factory.CreateDbContextAsync(ct);
            var changed = await db.Database.ExecuteSqlAsync(
                $"""
                UPDATE core.mobile_session SET "RevokedAt"=now()
                WHERE "Id"={id} AND "PersonId"={caller.PersonId} AND "AccountId"={caller.AccountId} AND "RevokedAt" IS NULL
                """,
                ct
            );
            return Result(id, changed);
        });

    private static string Result(Guid id, int changed) =>
        changed == 1
            ? JsonSerializer.Serialize(new { id })
            : throw new UnauthorizedAccessException(
                "This device is not active under this account. Refresh your device list."
            );
}
