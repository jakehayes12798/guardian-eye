using GuardianEye.Core.Import;
using GuardianEye.Data;
using GuardianEye.Lens.Pets.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GuardianEye.Lens.Pets;

public static class PetsServiceCollectionExtensions
{
    /// <summary>Registers the database contexts and document store the Pets tools need.</summary>
    public static IServiceCollection AddPetsLens(
        this IServiceCollection services,
        string connectionString,
        string documentRoot,
        DocumentFiles? documentFiles = null
    )
    {
        services.AddDbContextFactory<CoreDbContext>(o =>
            o.UseGuardianEyePostgres(connectionString, CoreModel.Schema)
        );
        services.AddDbContextFactory<PetsDbContext>(o =>
            o.UseGuardianEyePostgres(connectionString, PetsDbContext.Schema)
        );
        services.TryAddSingleton<CareReminderService>();
        services.AddSingleton(sp => new DocumentStore(
            sp.GetRequiredService<IDbContextFactory<PetsDbContext>>(),
            documentRoot,
            documentFiles
        ));
        services.AddSingleton<PetDocumentExtraction>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<PetCareShares>();
        return services;
    }
}
