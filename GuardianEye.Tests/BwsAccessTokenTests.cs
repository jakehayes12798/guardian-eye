using GuardianEye.Core.Configuration;
using Microsoft.Extensions.Configuration;

namespace GuardianEye.Tests;

/// <summary>The installed gateway uses the token in its settings file, never an ambient broader one.</summary>
public sealed class BwsAccessTokenTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value))
            .Build();

    /// <summary>The shared key is used, and it wins over a legacy per-feature key left in an older settings file.</summary>
    [Fact]
    public void The_shared_key_wins_over_legacy_keys()
    {
        var config = Config(
            (BwsAccessToken.SharedConfigKey, "synthetic-gateway-token"),
            ("GuardianEye:Plaid:BwsAccessToken", "synthetic-legacy-token")
        );

        Assert.Equal("synthetic-gateway-token", BwsAccessToken.FromConfiguration(config));
    }

    /// <summary>A settings file written before the shared key existed keeps working until the installer is re-run.</summary>
    [Theory]
    [InlineData("GuardianEye:Documents:BwsAccessToken")]
    [InlineData("GuardianEye:Plaid:BwsAccessToken")]
    [InlineData("GuardianEye:HealthSystems:BwsAccessToken")]
    public void Each_legacy_key_is_still_honored(string key)
    {
        Assert.Equal(
            "synthetic-legacy-token",
            BwsAccessToken.FromConfiguration(Config((key, "  synthetic-legacy-token  ")))
        );
    }

    /// <summary>A blank value is treated as no token, so an empty setting cannot replace a working environment token.</summary>
    [Fact]
    public void A_blank_token_is_not_a_token()
    {
        var applied = false;

        Assert.Null(
            BwsAccessToken.FromConfiguration(Config((BwsAccessToken.SharedConfigKey, "   ")))
        );
        Assert.False(
            BwsAccessToken.Apply(Config((BwsAccessToken.SharedConfigKey, "   ")), _ =>
                applied = true
            )
        );
        Assert.False(applied);
    }

    /// <summary>With no configured token (a developer's own session) the environment is left alone.</summary>
    [Fact]
    public void Without_a_configured_token_the_environment_is_untouched()
    {
        var applied = false;

        Assert.False(BwsAccessToken.Apply(Config(), _ => applied = true));
        Assert.False(applied);
    }

    /// <summary>A configured token is installed whether or not a variable is already set, so a machine-wide broad token cannot override it.</summary>
    [Fact]
    public void A_configured_token_replaces_an_ambient_one()
    {
        string? installed = null;

        var applied = BwsAccessToken.Apply(
            Config((BwsAccessToken.SharedConfigKey, "synthetic-gateway-token")),
            value => installed = value
        );

        Assert.True(applied);
        Assert.Equal("synthetic-gateway-token", installed);
    }
}
