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
    private async Task<MobileSession?> Check(string login, string? session)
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
            default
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

    /// <summary>Registration is idempotent, login-specific and permanently rejects a revoked session.</summary>
    [DbFact]
    public async Task Revocation_survives_renewal_and_cannot_target_another_member()
    {
        var a = fx.NewPerson();
        var b = fx.NewPerson();
        Assert.Null(await Check(a.Login, null));
        Assert.Null(await Check("https://example.invalid/|unknown", "session"));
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
        Assert.Null(await Check(a.Login, "session-two"));
        Assert.DoesNotContain("Tablet", await tools.ListDevices(default));
        Assert.Equal(first, await Check(a.Login, "session-one"));
        Assert.Equal(other, await Check(b.Login, "session-one"));
    }
}
