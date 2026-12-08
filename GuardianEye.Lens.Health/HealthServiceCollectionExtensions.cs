using GuardianEye.Data;
using GuardianEye.Lens.Health.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GuardianEye.Lens.Health;

public static class HealthServiceCollectionExtensions
{
    /// <summary>Registers the database contexts, access service and importer the Health tools need.</summary>
    public static IServiceCollection AddHealthLens(this IServiceCollection services, string connectionString, string documentRoot)
    {
        if (!services.Any(d => d.ServiceType == typeof(IDbContextFactory<CoreDbContext>)))
            services.AddDbContextFactory<CoreDbContext>(o => o.UseGuardianEyePostgres(connectionString, CoreModel.Schema));
        services.AddDbContextFactory<HealthDbContext>(o => o.UseGuardianEyePostgres(connectionString, HealthDbContext.Schema));
        services.AddSingleton<AccessService>();
        services.AddSingleton<ProviderDirectory>();
        services.AddSingleton(sp => new HealthImporter(sp.GetRequiredService<IDbContextFactory<HealthDbContext>>(), documentRoot));
        return services;
    }
}
