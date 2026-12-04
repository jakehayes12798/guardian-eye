using GuardianEye.Core.Logging;
using GuardianEye.Data;
using GuardianEye.Lens.Pets;
using GuardianEye.Lens.Pets.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;

const string LogPath = "C:/Dev/logs/guardianeye-pets.log";
const string DocumentRootKey = "GuardianEye:Documents:Root";
const string HouseholdNameKey = "GuardianEye:HouseholdName";

var migrate = args.Contains("--migrate");

// stdout is the MCP transport in server mode, so the console sink is only safe for --migrate.
SerilogSetup.Configure(includeConsoleSink: migrate, path: LogPath);

try
{
    var builder = Host.CreateApplicationBuilder(args.Where(a => a != "--migrate").ToArray());
    builder.Configuration
        .AddUserSecrets<PetsDbContext>(optional: true)
        .AddEnvironmentVariables();

    builder.Logging.ClearProviders();
    builder.Logging.AddSerilog();

    var connectionString = builder.Configuration[DatabaseConfig.ConnectionStringKey]
        ?? throw new InvalidOperationException(
            $"Missing '{DatabaseConfig.ConnectionStringKey}'. Set it with: dotnet user-secrets set \"{DatabaseConfig.ConnectionStringKey}\" \"Host=localhost;Database=guardianeye;Username=...;Password=...\" --project GuardianEye.Lens.Pets");
    var documentRoot = builder.Configuration[DocumentRootKey] ?? "C:/Dev/guardianeye-documents";

    builder.Services.AddDbContextFactory<CoreDbContext>(o => o.UseGuardianEyePostgres(connectionString, CoreModel.Schema));
    builder.Services.AddDbContextFactory<PetsDbContext>(o => o.UseGuardianEyePostgres(connectionString, PetsDbContext.Schema));
    builder.Services.AddSingleton(sp => new DocumentStore(sp.GetRequiredService<IDbContextFactory<PetsDbContext>>(), documentRoot));

    if (migrate)
    {
        using var host = builder.Build();
        var coreFactory = host.Services.GetRequiredService<IDbContextFactory<CoreDbContext>>();
        var petsFactory = host.Services.GetRequiredService<IDbContextFactory<PetsDbContext>>();

        await using (var core = await coreFactory.CreateDbContextAsync())
        {
            await core.Database.MigrateAsync();
            if (!await core.Households.AnyAsync())
            {
                var name = builder.Configuration[HouseholdNameKey] ?? "Household";
                core.Households.Add(new Household { Name = name });
                await core.SaveChangesAsync();
                Log.Information("Created household '{Name}'", name);
            }
        }
        await using (var pets = await petsFactory.CreateDbContextAsync())
            await pets.Database.MigrateAsync();

        Directory.CreateDirectory(documentRoot);
        Log.Information("Database is up to date. Document store: {Root}", documentRoot);
        return;
    }

    builder.Services
        .AddMcpServer()
        .WithStdioServerTransport()
        .WithToolsFromAssembly();

    await builder.Build().RunAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Pets Lens failed");
    if (migrate) Console.Error.WriteLine(ex.Message);
    throw;
}
finally
{
    await Log.CloseAndFlushAsync();
}
