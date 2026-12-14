using System.Security.Claims;
using GuardianEye.Gateway;

namespace GuardianEye.Tests;

/// <summary>Access is decided only by the allow-list: a token that already carries an access claim gets no credit for it.</summary>
public class GatewayAccessClaimTests
{
    /// <summary>Only the category and a server-generated reference may leave the diagnostic boundary.</summary>
    [Theory]
    [InlineData("'private' is not a valid yyyy-MM-dd date.", "invalid-date")]
    [InlineData("Not permitted: private", "access")]
    [InlineData("private", "tool-failure")]
    [InlineData("Invalid argument: private", "input")]
    public void Mobile_tool_diagnostics_are_bounded(string raw, string expected)
    {
        var failure = MobileToolError.Redact([raw]);
        Assert.Equal(expected, failure.Category);
        Assert.True(Guid.TryParseExact(failure.Reference, "N", out _));
        Assert.DoesNotContain("private", failure.ToString());
    }

    private const string Issuer = "https://issuer.example/";
    private const string Allowed = Issuer + "|user-1";

    private static HouseholdAccessClaims Transformer(string access = "read") =>
        new(
            new GatewayOptions
            {
                MobileClientIds = ["mobile"],
                Users =
                [
                    new GatewayUser
                    {
                        Subject = Allowed,
                        Name = "Allowed",
                        Access = access,
                    },
                ],
            }
        );

    private static ClaimsPrincipal Principal(string sub, params Claim[] extra)
    {
        var identity = new ClaimsIdentity(
            [new Claim("iss", Issuer), new Claim("sub", sub), .. extra],
            "test"
        );
        return new ClaimsPrincipal(identity);
    }

    private static string[] AccessClaims(ClaimsPrincipal p) =>
        p.Claims.Where(c => c.Type == GatewayPolicy.AccessClaim).Select(c => c.Value).ToArray();

    [Fact]
    public async Task A_forged_access_claim_is_removed_for_a_person_not_on_the_allow_list()
    {
        var forged = Principal("someone-else", new Claim(GatewayPolicy.AccessClaim, "write"));

        var result = await Transformer().TransformAsync(forged);

        Assert.Empty(AccessClaims(result));
    }

    [Fact]
    public async Task A_forged_access_claim_never_raises_an_allow_listed_persons_access()
    {
        var forged = Principal("user-1", new Claim(GatewayPolicy.AccessClaim, "write"));

        var result = await Transformer("read").TransformAsync(forged);

        Assert.Equal(["read"], AccessClaims(result));
    }

    [Fact]
    public async Task An_allow_listed_person_gets_the_access_the_allow_list_gives()
    {
        var result = await Transformer("write").TransformAsync(Principal("user-1"));

        Assert.Equal(["write"], AccessClaims(result));
    }

    [Fact]
    public async Task Transforming_twice_does_not_duplicate_or_keep_a_stale_claim()
    {
        var transformer = Transformer("read");

        var once = await transformer.TransformAsync(Principal("user-1"));
        var twice = await transformer.TransformAsync(once);

        Assert.Equal(["read"], AccessClaims(twice));
    }

    [Fact]
    public async Task An_unauthenticated_caller_is_left_untouched()
    {
        var anonymous = new ClaimsPrincipal(new ClaimsIdentity());

        var result = await Transformer().TransformAsync(anonymous);

        Assert.Same(anonymous, result);
    }

    /// <summary>A native token must carry the corresponding API scope and cannot exceed local access.</summary>
    [Theory]
    [InlineData("write", "openid", null)]
    [InlineData("write", "guardianeye:write", null)]
    [InlineData("write", "guardianeye:read", "read")]
    [InlineData("read", "guardianeye:read guardianeye:write", "read")]
    [InlineData("write", "guardianeye:read guardianeye:write", "write")]
    public async Task Native_tokens_require_matching_scopes(
        string access,
        string scopes,
        string? expected
    )
    {
        foreach (var name in new[] { "azp", "client_id" })
        {
            var principal = Principal(
                "user-1",
                new Claim(name, "mobile"),
                new Claim("scope", scopes)
            );
            var transformed = await Transformer(access).TransformAsync(principal);
            Assert.Equal(expected, GatewayPolicy.AccessOf(transformed));
        }
    }
}
