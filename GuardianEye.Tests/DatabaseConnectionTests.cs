using GuardianEye.Core.Configuration;
using GuardianEye.Data;
using Microsoft.Extensions.Configuration;

namespace GuardianEye.Tests;

/// <summary>How every Lens and the gateway find the shared database connection string. Fixtures are synthetic.</summary>
public class DatabaseConnectionTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value))
            .Build();

    [Fact]
    public void An_explicit_connection_string_wins_and_the_vault_is_not_asked()
    {
        var config = Config(
            (DatabaseConnection.ConnectionStringKey, "Host=svc;Database=d"),
            (DatabaseConnection.SecretIdKey, "an-id")
        );

        var result = DatabaseConnection.Resolve(
            config,
            "Proj",
            _ => throw new InvalidOperationException("vault must not be read")
        );

        Assert.Equal("Host=svc;Database=d", result);
    }

    [Fact]
    public void Without_an_explicit_string_the_vault_secret_is_read_by_id()
    {
        string? asked = null;
        var config = Config((DatabaseConnection.SecretIdKey, "secret-123"));

        var result = DatabaseConnection.Resolve(
            config,
            "Proj",
            id =>
            {
                asked = id;
                return "Host=vault;Database=d";
            }
        );

        Assert.Equal("secret-123", asked);
        Assert.Equal("Host=vault;Database=d", result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void A_missing_secret_id_names_the_key_and_the_project(string? id)
    {
        var config = id is null ? Config() : Config((DatabaseConnection.SecretIdKey, id));

        var ex = Assert.Throws<InvalidOperationException>(() =>
            DatabaseConnection.Resolve(config, "GuardianEye.Lens.Pets", _ => "unused")
        );

        Assert.Contains(DatabaseConnection.SecretIdKey, ex.Message);
        Assert.Contains("GuardianEye.Lens.Pets", ex.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void An_unreadable_secret_fails_with_a_clear_message_that_holds_only_the_id(
        string? value
    )
    {
        var config = Config((DatabaseConnection.SecretIdKey, "secret-abc"));

        var ex = Assert.Throws<InvalidOperationException>(() =>
            DatabaseConnection.Resolve(config, "Proj", _ => value)
        );

        Assert.Contains("BWS_ACCESS_TOKEN", ex.Message);
        Assert.Contains("secret-abc", ex.Message);
    }

    [Fact]
    public void The_two_copies_of_the_connection_string_key_agree() =>
        Assert.Equal(DatabaseConfig.ConnectionStringKey, DatabaseConnection.ConnectionStringKey);
}
