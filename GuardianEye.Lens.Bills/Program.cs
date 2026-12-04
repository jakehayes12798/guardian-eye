using GuardianEye.Core.Configuration;
using GuardianEye.Core.Logging;
using GuardianEye.Lens.Bills.Interfaces;
using GuardianEye.Lens.Bills.Services;
using GuardianEye.Lens.Bills.Sources;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using System;
using System.Reflection;

namespace GuardianEye.Lens.Bills;

internal static class Program
{
    public static async Task Main(string[] args)
    {
        if (args.Contains("--console"))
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
        var serviceProvider = BuildServiceProvider();

        var orchestrator = serviceProvider.GetRequiredService<BillsOrchestrator>();
        try
        {
            var results = await orchestrator.RunAllAsync();

            results = results.OrderBy(r => r.DueDate).ToList();

            Log.Information("--- RESULTS ---");
            foreach (var bill in results)
            {
                Log.Information("Fetched bill {Name} due {DueDate:d} for {AmountDue:c}: {@Bill}", bill.Name, bill.DueDate, bill.AmountDue, bill);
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
        builder.Configuration
            .AddUserSecrets(Assembly.GetExecutingAssembly())
            .AddSecretsManager(SecretMappings);

        builder.Logging.ClearProviders();
        builder.Logging.AddSerilog();

        builder.Services
            // --== ORCHESTRATOR ==-- //
            .AddSingleton<BillsOrchestrator>()

            // --== SOURCES ==-- //
            .AddSingleton<IBillSource, FirstEnergyBillSource>()
            .AddSingleton<IBillSource, ExampleBillSource>()
            .AddSingleton<IBillSource, FamilyMobileBillSource>();

        builder.Services
            .AddMcpServer()
            .WithStdioServerTransport()
            .WithToolsFromAssembly();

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

    // Bitwarden Secrets Manager secret IDs - replace these placeholders with your real secret IDs once
    // you've created them in your Secrets Manager account (see docs/adr/0005-secrets-via-bitwarden-on-host.md).
    private static readonly SecretMapping[] SecretMappings =
    [
        new("00000000-0000-0000-0000-000000000001", "FirstEnergy:Username"), // TODO: replace with real secret ID
        new("00000000-0000-0000-0000-000000000002", "FirstEnergy:Password"), // TODO: replace with real secret ID
        new("00000000-0000-0000-0000-000000000003", "FamilyMobile:PhoneNumber"), // TODO: replace with real secret ID
        new("00000000-0000-0000-0000-000000000004", "FamilyMobile:Password"), // TODO: replace with real secret ID
    ];

    private static IConfiguration BuildConfiguration() =>
        new ConfigurationBuilder()
            .AddUserSecrets(Assembly.GetExecutingAssembly())
            .AddSecretsManager(SecretMappings)
            .Build();
}
