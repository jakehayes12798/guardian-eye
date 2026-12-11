using GuardianEye.Lens.Health.Services;

namespace GuardianEye.Tests;

/// <summary>Vault secret reads report caller-specific purpose and preserve the underlying cause.</summary>
public sealed class VaultSecretsTests
{
    /// <summary>A missing vault value produces one actionable error naming the requested setting.</summary>
    [Fact]
    public void A_missing_value_names_the_item_and_secret_purpose_once()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            VaultSecrets.ReadValue(
                "synthetic-vault-item",
                "OAuth client ID for example.org",
                _ => null
            )
        );

        Assert.Equal(
            "Secrets Manager item 'synthetic-vault-item' returned no value for OAuth client ID for example.org. Verify the item ID and project access.",
            error.Message
        );
        Assert.Null(error.InnerException);
    }

    /// <summary>A failed vault read includes the item, caller purpose, underlying cause, and recovery steps.</summary>
    [Fact]
    public void A_reader_failure_preserves_the_cause_and_names_the_secret_purpose()
    {
        var cause = new InvalidOperationException("synthetic access denied");

        var error = Assert.Throws<InvalidOperationException>(() =>
            VaultSecrets.ReadValue(
                "synthetic-vault-item",
                "OAuth client secret for example.org",
                _ => throw cause
            )
        );

        Assert.Equal(
            "Could not read OAuth client secret for example.org from Secrets Manager item 'synthetic-vault-item': synthetic access denied Check BWS_ACCESS_TOKEN, bws availability, and project access.",
            error.Message
        );
        Assert.Same(cause, error.InnerException);
    }
}
