using GuardianEye.Core.Configuration;
using GuardianEye.Core.Import;
using GuardianEye.Data;
using GuardianEye.Lens.Health.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GuardianEye.Lens.Health;

public static class HealthServiceCollectionExtensions
{
    /// <summary>Registers the database contexts, access service and importer the Health tools need.</summary>
    public static IServiceCollection AddHealthLens(
        this IServiceCollection services,
        string connectionString,
        string documentRoot,
        DocumentFiles? documentFiles = null
    )
    {
        if (!services.Any(d => d.ServiceType == typeof(IDbContextFactory<CoreDbContext>)))
            services.AddDbContextFactory<CoreDbContext>(o =>
                o.UseGuardianEyePostgres(connectionString, CoreModel.Schema)
            );
        services.AddDbContextFactory<HealthDbContext>(o =>
            o.UseGuardianEyePostgres(connectionString, HealthDbContext.Schema)
        );
        services.AddSingleton<AccessService>();
        services.TryAddSingleton<CareReminderService>();
        services.AddSingleton<ProviderDirectory>();
        services.AddSingleton(sp => new HealthImporter(
            sp.GetRequiredService<IDbContextFactory<HealthDbContext>>(),
            sp.GetRequiredService<IDbContextFactory<CoreDbContext>>(),
            documentRoot,
            documentFiles
        ));
        services.TryAddSingleton(sp => new CallRecordingService(
            sp.GetRequiredService<IDbContextFactory<CoreDbContext>>(),
            documentRoot,
            documentFiles ?? new DocumentFiles()
        ));
        return services;
    }

    /// <summary>
    /// Registers connecting an Epic record from chat (ADR-0019). Only the gateway calls this: it serves the /health-systems/callback route the
    /// sign-in returns to, so a process without that route must not offer the tool. Needs <c>bws</c> and <c>BWS_ACCESS_TOKEN</c>.
    /// </summary>
    public static IServiceCollection AddHealthSystemSignIn(
        this IServiceCollection services,
        IConfiguration config,
        string documentRoot,
        DocumentFiles? documentFiles = null
    )
    {
        // The service has no user profile to hold the machine-account token, so a locked-down settings file may carry it into this process.
        if (
            config["GuardianEye:HealthSystems:BwsAccessToken"] is { Length: > 0 } token
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BWS_ACCESS_TOKEN"))
        )
            Environment.SetEnvironmentVariable("BWS_ACCESS_TOKEN", token);
        var options = HealthSystemOptions.From(config);
        services.AddSingleton(options);
        services.AddSingleton<HealthSignInStore>();
        services.AddSingleton<HealthSyncGate>();
        services.AddSingleton(sp => new HealthSystemConnector(
            sp.GetRequiredService<IDbContextFactory<HealthDbContext>>(),
            sp.GetRequiredService<HealthImporter>(),
            documentRoot,
            new BwsRefreshTokenStore(options.TokenProjectId ?? "")
        ));
        services.AddSingleton(sp => new HealthSystemSignIn(
            options,
            sp.GetRequiredService<HealthSignInStore>(),
            sp.GetRequiredService<AccessService>(),
            sp.GetRequiredService<IDbContextFactory<HealthDbContext>>(),
            sp.GetRequiredService<IDbContextFactory<CoreDbContext>>(),
            sp.GetRequiredService<HealthSystemConnector>(),
            new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(60),
            },
            VaultSecrets.ReadAsync,
            sp.GetRequiredService<HealthSyncGate>()
        ));
        return services;
    }
}
