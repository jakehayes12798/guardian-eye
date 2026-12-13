using System;
using System.Reflection;
using GuardianEye.Core.Configuration;
using GuardianEye.Core.Logging;
using GuardianEye.Lens.Bills.Interfaces;
using GuardianEye.Lens.Bills.Services;
using GuardianEye.Lens.Bills.Sources;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Serilog;

namespace GuardianEye.Lens.Bills;

internal static class Program
{
    public static async Task Main(string[] args)
    {
        if (args.Contains("--migrate"))
        {
            using var services = BuildServiceProvider();
            await services.GetRequiredService<BillHistory>().MigrateAsync();
            Console.WriteLine("Bills database is up to date.");
        }
        else if (args.Contains("--console"))
        {
            await RunConsoleAsync();
        }
        else
        {
            await RunMcpServerAsync();
        }
    }

    // --== CONSOLE MODE (manual, one-shot run with console + Seq logging) ==-- //

    private static async Task RunConsoleAsync()
    {
        Console.WriteLine("Starting Bills Lens...");

        SerilogSetup.Configure(includeConsoleSink: true, path: LogPath);
        using var serviceProvider = BuildServiceProvider();

        var orchestrator = serviceProvider.GetRequiredService<BillsOrchestrator>();
        try
        {
            var results = await orchestrator.RunAllAsync();

            results = results.OrderBy(r => r.DueDate).ToList();

            Log.Information("--- RESULTS ---");
            foreach (var bill in results)
            {
                Log.Information(
                    "Fetched bill {Name} due {DueDate:d} for {AmountDue:c}: {@Bill}",
                    bill.Name,
                    bill.DueDate,
                    bill.AmountDue,
                    bill
                );
            }
        }
        finally
        {
            await Log.CloseAndFlushAsync();
        }
    }

    private static ServiceProvider BuildServiceProvider()
    {
        var serviceProvider = new ServiceCollection()
            // --== CONFIG ==-- //
            .AddSingleton(BuildConfiguration())
            // --== LOGGING ==-- //
            .AddLogging(builder =>
            {
                builder.ClearProviders();
                builder.AddSerilog();
            })
            // --== ORCHESTRATOR ==-- //
            .AddSingleton(sp =>
                NpgsqlDataSource.Create(
                    DatabaseConnection.Resolve(
                        sp.GetRequiredService<IConfiguration>(),
                        "GuardianEye.Lens.Bills"
                    )
                )
            )
            .AddSingleton<BillHistory>()
            .AddSingleton<BillsOrchestrator>()
            // --== SOURCES ==-- //
            .AddSingleton<IBillSource, FirstEnergyBillSource>()
            .AddSingleton<IBillSource, ExampleBillSource>()
            .AddSingleton<IBillSource, FamilyMobileBillSource>()
            // --== FINALIZE ==-- //
            .BuildServiceProvider();

        return serviceProvider;
    }

    // --== MCP SERVER MODE (stdio; this is what Claude/other MCP clients launch) ==-- //

    private static async Task RunMcpServerAsync()
    {
        // No console sink here: stdout is the MCP transport, so only File + Seq logging is safe.
        SerilogSetup.Configure(includeConsoleSink: false, path: LogPath);

        var builder = Host.CreateApplicationBuilder();
        builder
            .Configuration.AddUserSecrets(Assembly.GetExecutingAssembly())
            .AddSecretsManager(LoadSecretMappings());

        builder.Logging.ClearProviders();
        builder.Logging.AddSerilog();

        builder
            .Services
            // --== ORCHESTRATOR ==-- //
            .AddSingleton(sp =>
                NpgsqlDataSource.Create(
                    DatabaseConnection.Resolve(
                        sp.GetRequiredService<IConfiguration>(),
                        "GuardianEye.Lens.Bills"
                    )
                )
            )
            .AddSingleton<BillHistory>()
            .AddSingleton<BillsOrchestrator>()
            // --== SOURCES ==-- //
            .AddSingleton<IBillSource, FirstEnergyBillSource>()
            .AddSingleton<IBillSource, ExampleBillSource>()
            .AddSingleton<IBillSource, FamilyMobileBillSource>();

        builder.Services.AddMcpServer().WithStdioServerTransport().WithToolsFromAssembly();

        try
        {
            await builder.Build().RunAsync();
        }
        finally
        {
            await Log.CloseAndFlushAsync();
        }
    }

    // --== SHARED ==-- //

    private const string LogPath = "C:/Dev/logs/guardianeye-bills.log";

    // Bitwarden Secrets Manager secret IDs live in User Secrets (or environment variables), not in source:
    //   GuardianEye:Lens:Bills:SecretIds:FirstEnergy.Username = <secret id>
    // The key after "SecretIds:" is the config key the secret value is written to, with "." standing in for ":".
    // See docs/adr/0005-secrets-via-bitwarden-on-host.md and scripts/setup-bitwarden-secrets-manager.sh.
    private static SecretMapping[] LoadSecretMappings()
    {
        var ids = new ConfigurationBuilder()
            .AddUserSecrets(Assembly.GetExecutingAssembly())
            .AddEnvironmentVariables()
            .Build();
        return ids.GetSection("GuardianEye:Lens:Bills:SecretIds")
            .GetChildren()
            .Where(c => !string.IsNullOrWhiteSpace(c.Value))
            .Select(c => new SecretMapping(c.Value!, c.Key.Replace(".", ":")))
            .ToArray();
    }

    private static IConfiguration BuildConfiguration() =>
        new ConfigurationBuilder()
            .AddUserSecrets(Assembly.GetExecutingAssembly())
            .AddEnvironmentVariables()
            .AddSecretsManager(LoadSecretMappings())
            .Build();
}
