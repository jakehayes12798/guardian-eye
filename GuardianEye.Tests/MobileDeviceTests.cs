using System.Security.Claims;
using GuardianEye.Data;
using GuardianEye.Gateway;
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

    private MobileDevices For(MobileSession session)
    {
        var context = new DefaultHttpContext();
        context.Features.Set(session);
        return new MobileDevices(
            fx.Get<IDbContextFactory<CoreDbContext>>(),
            new HttpContextAccessor { HttpContext = context }
        );
    }

    /// <summary>Removing a login invalidates its sessions even after the same login is linked again.</summary>
    [DbFact]
    public async Task Unlink_preserves_session_tombstones()
    {
        var owner = fx.NewPerson();
        var session = Assert.IsType<MobileSession>(await Check(owner.Login, "first"));
        Assert.NotNull(await Check(owner.Login, "second"));
        await For(session).RevokeDevice(session.Id, default);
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
        var tools = For(first);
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
}
