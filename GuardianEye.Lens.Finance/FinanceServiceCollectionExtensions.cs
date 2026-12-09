using Going.Plaid;
using GuardianEye.Core.Configuration;
using GuardianEye.Data;
using GuardianEye.Lens.Finance.Interfaces;
using GuardianEye.Lens.Finance.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GuardianEye.Lens.Finance;

public static class FinanceServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Finance Lens: its database contexts, access service, Plaid source, ingestor, and linking from chat. Linking needs
    /// <c>bws</c> and <c>BWS_ACCESS_TOKEN</c> (the Plaid client id and secret and each access token live in Secrets Manager) and the
    /// gateway's /plaid routes; without <c>GuardianEye:Plaid</c> configured the read tools still work and the link tool says it is not set up.
    /// </summary>
    public static IServiceCollection AddFinanceLens(
        this IServiceCollection services,
        string connectionString,
        IConfiguration config
    )
    {
        if (!services.Any(d => d.ServiceType == typeof(IDbContextFactory<CoreDbContext>)))
            services.AddDbContextFactory<CoreDbContext>(o =>
                o.UseGuardianEyePostgres(connectionString, CoreModel.Schema)
            );
        services.AddDbContextFactory<FinanceDbContext>(o =>
            o.UseGuardianEyePostgres(connectionString, FinanceDbContext.Schema)
        );
        services.AddSingleton<AccessService>();

        // The service has no user profile to hold the machine-account token, so a locked-down settings file may carry it into this process.
        if (
            config["GuardianEye:Plaid:BwsAccessToken"] is { Length: > 0 } token
            && string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("BWS_ACCESS_TOKEN"))
        )
            System.Environment.SetEnvironmentVariable("BWS_ACCESS_TOKEN", token);
        var options = PlaidLinkOptions.From(config);
        services.AddSingleton(options);
        services.AddSingleton<PlaidLinkStore>();
        services.AddSingleton<IPlaidTokenStore>(_ => new BwsPlaidTokenStore(
            options.TokenProjectId ?? ""
        ));
        services.AddSingleton<IFinanceSource>(_ => new PlaidFinanceSource(
            new Lazy<PlaidClient>(() => CreateClient(options))
        ));
        services.AddSingleton<FinanceIngestor>();
        services.AddSingleton<PlaidWebhookVerifier>();
        services.AddSingleton<PlaidWebLink>();
        services.AddSingleton<PlaidSyncRetryService>();
        // A webhook is acknowledged before its sync runs; this retries failures and catches missed notifications. Only where Plaid is set up.
        if (options.IsConfigured)
            services.AddHostedService(sp => sp.GetRequiredService<PlaidSyncRetryService>());
        return services;
    }

    private static PlaidClient CreateClient(PlaidLinkOptions options)
    {
        var clientId = PlaidSecrets.Read(options.ClientIdSecretId, "Plaid client id");
        var secret = PlaidSecrets.Read(options.ClientSecretSecretId, "Plaid client secret");
        var environment = string.Equals(
            options.Environment,
            "Production",
            StringComparison.OrdinalIgnoreCase
        )
            ? Going.Plaid.Environment.Production
            : Going.Plaid.Environment.Sandbox;
        return new PlaidClient(environment, secret: secret, clientId: clientId);
    }
}

/// <summary>Reads a Plaid credential from Bitwarden Secrets Manager (the <c>bws</c> CLI and <c>BWS_ACCESS_TOKEN</c>). Configuration holds only the secret's id.</summary>
public static class PlaidSecrets
{
    public static string Read(string? secretId, string what)
    {
        if (secretId is not { Length: > 0 })
            throw new InvalidOperationException(
                $"No Secrets Manager id is configured for the {what}."
            );
        var fromVault = new ConfigurationBuilder()
            .AddSecretsManager([new SecretMapping(secretId, "Secret")])
            .Build();
        return fromVault["Secret"]?.Trim()
            ?? throw new InvalidOperationException(
                $"Could not read the {what} from Secrets Manager (is BWS_ACCESS_TOKEN set and bws installed?)."
            );
    }
}
