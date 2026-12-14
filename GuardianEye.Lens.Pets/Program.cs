using GuardianEye.Core.Configuration;
using GuardianEye.Core.Import;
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
var checkHealth = args.Contains("--check-health");

// stdout is the MCP transport in server mode, so the console sink is only safe for --migrate.
SerilogSetup.Configure(includeConsoleSink: migrate && !checkHealth, path: LogPath);

try
{
    var builder = Host.CreateApplicationBuilder(
        args.Where(a => a is not ("--migrate" or "--check-health")).ToArray()
    );
    builder.Configuration.AddUserSecrets<PetsDbContext>(optional: true).AddEnvironmentVariables();

    builder.Logging.ClearProviders();
    builder.Logging.AddSerilog();

    var connectionString = DatabaseConnection.Resolve(
        builder.Configuration,
        "GuardianEye.Lens.Pets"
    );
    var documentRoot = builder.Configuration[DocumentRootKey] ?? "C:/Dev/guardianeye-documents";

    builder.Services.AddPetsLens(
        connectionString,
        documentRoot,
        DocumentFiles.FromConfiguration(builder.Configuration)
    );

    if (checkHealth)
    {
        using var host = builder.Build();
        await LensReadiness.VerifyAsync<PetsDbContext>(host.Services);
        Console.WriteLine("Lens is ready.");
        return;
    }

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
        Directory.CreateDirectory(Path.Combine(documentRoot, "Pending"));
        Directory.CreateDirectory(Path.Combine(documentRoot, "Processed"));
        Log.Information("Database is up to date. Document store: {Root}", documentRoot);
        return;
    }

    builder
        .Services.AddMcpServer(o => o.ServerInstructions = PetsInstructions.Text)
        .WithStdioServerTransport()
        .WithToolsFromAssembly();

    await builder.Build().RunAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Pets Lens failed");
    if (checkHealth)
    {
        Console.Error.WriteLine(
            $"Lens readiness failed. See {LogPath} for the cause and next step."
        );
        Environment.ExitCode = 1;
        return;
    }
    if (migrate)
        Console.Error.WriteLine(ex.Message);
    throw;
}
finally
{
    await Log.CloseAndFlushAsync();
}
