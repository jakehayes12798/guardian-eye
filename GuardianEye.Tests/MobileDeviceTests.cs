using System.Security.Claims;
using System.Text.Json;
using GuardianEye.Data;
using GuardianEye.Gateway;
using GuardianEye.Lens.Health.Tools;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Tests;

/// <summary>Native sessions are scoped to a linked login, even on a shared phone.</summary>
[Collection("db")]
public sealed class MobileDeviceTests(DbFixture fx)
{
    private async Task<MobileSession?> Check(
        string login,
        string? session,
        Action<string>? reject = null
    )
    {
        var parts = login.Split('|', 2);
        var identity = new ClaimsIdentity(
            [new Claim("iss", parts[0]), new Claim("sub", parts[1])],
            "test"
        );
        if (session is not null)
            identity.AddClaim(new Claim("sid", session));
        await using var db = fx.Core();
        return await MobileSession.CheckAsync(
            db,
            new ClaimsPrincipal(identity),
            "sid",
            "android",
            default,
            reject
        );
    }

    private static IHttpContextAccessor ContextFor(MobileSession session)
    {
        var context = new DefaultHttpContext();
        context.Features.Set(session);
        return new HttpContextAccessor { HttpContext = context };
    }

    /// <summary>Removing a login invalidates its sessions even after the same login is linked again.</summary>
    [DbFact]
    public async Task Unlink_preserves_session_tombstones()
    {
        var owner = fx.NewPerson();
        var session = Assert.IsType<MobileSession>(await Check(owner.Login, "first"));
        Assert.NotNull(await Check(owner.Login, "second"));
        await new MobileDevices(
            fx.Get<IDbContextFactory<CoreDbContext>>(),
            ContextFor(session)
        ).RevokeDevice(session.Id, default);
        await using var db = fx.Core();
        await db.PersonAccounts.Where(a => a.Id == session.AccountId).ExecuteDeleteAsync();
        Assert.Null(await Check(owner.Login, "second"));
        db.PersonAccounts.Add(
            new PersonAccount
            {
                PersonId = owner.Id,
                Login = owner.Login,
                HouseholdId = fx.HouseholdId,
            }
        );
        await db.SaveChangesAsync();
        Assert.Null(await Check(owner.Login, "first"));
        Assert.Null(await Check(owner.Login, "second"));
        Assert.NotNull(await Check(owner.Login, "fresh"));
    }

    /// <summary>Registration is idempotent, login-specific and permanently rejects a revoked session.</summary>
    [DbFact]
    public async Task Revocation_survives_renewal_and_cannot_target_another_member()
    {
        var a = fx.NewPerson();
        var b = fx.NewPerson();
        var causes = new List<string>();
        Assert.Null(await Check(a.Login, null, causes.Add));
        Assert.Null(await Check("https://example.invalid/|unknown", "session", causes.Add));
        Assert.Equal(["missing-session-claim", "unlinked-login"], causes);
        var first = Assert.IsType<MobileSession>(await Check(a.Login, "session-one"));
        Assert.Equal(first, await Check(a.Login, "session-one"));
        var second = Assert.IsType<MobileSession>(await Check(a.Login, "session-two"));
        var other = Assert.IsType<MobileSession>(await Check(b.Login, "session-one"));
        var tools = new MobileDevices(
            fx.Get<IDbContextFactory<CoreDbContext>>(),
            ContextFor(first)
        );
        var list = await tools.ListDevices(default);
        Assert.Contains(second.Id.ToString(), list);
        Assert.DoesNotContain(other.Id.ToString(), list);
        Assert.DoesNotContain("session-one", list);
        foreach (var invalid in new[] { " ", new string('a', 49), "a\nb" })
            await Assert.ThrowsAsync<ArgumentException>(() =>
                tools.RenameDevice(first.Id, invalid, default)
            );
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            tools.RenameDevice(other.Id, "Tablet", default)
        );
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            tools.RevokeDevice(other.Id, default)
        );
        await tools.RenameDevice(second.Id, "Tablet", default);
        Assert.Contains("Tablet", await tools.ListDevices(default));
        await tools.RevokeDevice(second.Id, default);
        Assert.Null(await Check(a.Login, "session-two", causes.Add));
        Assert.Equal("revoked-or-relinked-session", causes.Last());
        Assert.DoesNotContain("Tablet", await tools.ListDevices(default));
        Assert.Equal(first, await Check(a.Login, "session-one"));
        Assert.Equal(other, await Check(b.Login, "session-one"));
    }

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;

        /// <summary>Supplies a controlled UTC time for consent and check intervals.</summary>
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static Guid Version(string json) =>
        JsonSerializer.Deserialize<JsonElement>(json).GetProperty("version").GetGuid();

    /// <summary>Checking is opt-in, serialized, rate limited across devices, and stopped by either pause.</summary>
    [DbFact]
    public async Task Monitor_requires_current_consent_and_respects_limits()
    {
        var owner = fx.NewPerson();
        var other = fx.NewPerson();
        var session = Assert.IsType<MobileSession>(await Check(owner.Login, "one"));
        var second = Assert.IsType<MobileSession>(await Check(owner.Login, "two"));
        var unrelated = Assert.IsType<MobileSession>(await Check(other.Login, "one"));
        var clock = new Clock();
        var http = ContextFor(session);
        var tools = new MonitorTools(
            fx.Get<IDbContextFactory<CoreDbContext>>(),
            http,
            fx.Get<HealthTools>(),
            clock
        );
        using var scope = DbFixture.As(owner.Login);
        Assert.Equal("[]", await tools.Check(default));
        var proposal = Version(await tools.Change("daily", Guid.Empty, default));
        Assert.Equal("[]", await tools.Check(default));
        using (DbFixture.As(other.Login))
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => tools.Inspect(default));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.Change("approve", proposal, default)
            );
            http.HttpContext!.Features.Set(unrelated);
            Assert.Equal(Guid.Empty, Version(await tools.Inspect(default)));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                tools.Change("approve", proposal, default)
            );
            Assert.Equal("[]", await tools.Check(default));
        }
        http.HttpContext!.Features.Set(second);
        var denied = Version(await tools.Change("deny", proposal, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tools.Change("approve", proposal, default)
        );
        proposal = Version(await tools.Change("daily", denied, default));
        clock.Now = clock.Now.AddMinutes(11);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tools.Change("approve", proposal, default)
        );
        var updated = Version(await tools.Change("weekly", proposal, default));
        var active = Version(await tools.Change("approve", updated, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tools.Change("approve", updated, default)
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tools.Change("daily", active, default)
        );
        var results = await Task.WhenAll(tools.Check(default), tools.Check(default));
        Assert.Single(results, x => x.Contains("\"due\":0"));
        Assert.Single(results, x => x == "[]");
        http.HttpContext.Features.Set(session);
        clock.Now = clock.Now.AddDays(6);
        Assert.Equal("[]", await tools.Check(default));
        clock.Now = clock.Now.AddDays(1);
        Assert.Contains("\"due\":0", await tools.Check(default));
        var paused = Version(
            await tools.Change("pause", Version(await tools.Inspect(default)), default)
        );
        clock.Now = clock.Now.AddDays(8);
        Assert.Equal("[]", await tools.Check(default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tools.Change("approve", paused, default)
        );
        var daily = Version(await tools.Change("daily", paused, default));
        await tools.Change("approve", daily, default);
        var stopped = Version(await tools.Change("emergency", Guid.Empty, default));
        Assert.Equal("[]", await tools.Check(default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tools.Change("approve", daily, default)
        );
        await tools.Change("revoke", stopped, default);
        Assert.Equal("[]", await tools.Check(default));
        var history = await tools.Inspect(default);
        Assert.Contains("emergency", history);
        Assert.Contains("checked", history);
        await using (var db = fx.Core())
        {
            await db
                .PersonAccounts.Where(account => account.Id == session.AccountId)
                .ExecuteDeleteAsync();
            var events = await db
                .Database.SqlQuery<Guid>(
                    $"""SELECT "Version" AS "Value" FROM core.monitor_event WHERE "AccountId"={session.AccountId}"""
                )
                .ToListAsync();
            Assert.Contains(stopped, events);
        }
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => tools.Inspect(default));
        Assert.DoesNotContain(owner.Login, history);
        Assert.DoesNotContain(owner.Name, history);
        http.HttpContext.Features.Set<MobileSession>(null);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => tools.Check(default));
    }
}
