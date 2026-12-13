using GuardianEye.Data;
using GuardianEye.Lens.Health;
using GuardianEye.Lens.Pets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GuardianEye.Tests;

[Collection("db")]
public sealed class LensReadinessTests(DbFixture fixture)
{
    /// <summary>Checks actual app databases for both the Pets and Health Lens.</summary>
    [DbFact]
    public async Task Current_lens_schemas_are_ready()
    {
        await LensReadiness.VerifyAsync<PetsDbContext>(fixture.Services!);
        await LensReadiness.VerifyAsync<HealthDbContext>(fixture.Services!);
    }

    /// <summary>Checks that a reachable database without the Lens migration is rejected.</summary>
    [DbFact]
    public async Task Missing_lens_migrations_report_the_schema_and_next_step()
    {
        var services = new ServiceCollection();
        services.AddDbContextFactory<CoreDbContext>(options =>
            options.UseGuardianEyePostgres(fixture.ConnectionString!, "core")
        );
        services.AddDbContextFactory<PetsDbContext>(options =>
            options.UseGuardianEyePostgres(fixture.ConnectionString!, "readiness_missing")
        );
        using var provider = services.BuildServiceProvider();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            LensReadiness.VerifyAsync<PetsDbContext>(provider)
        );
        Assert.Contains("PetsDbContext", error.Message);
        Assert.Contains("Apply pending migrations", error.Message);
    }
}
