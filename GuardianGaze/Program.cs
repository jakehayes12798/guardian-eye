using GuardianGaze.Configuration;
using GuardianGaze.GuardianEyes;
using GuardianGaze.Interfaces;
using GuardianGaze.Scrapers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using Serilog;
using Serilog.Configuration;
using System;
using System.Reflection;

namespace GuardianGaze;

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
        Console.WriteLine("Starting Bill Scraper...");

        ConfigureSerilog(includeConsoleSink: true);
        var serviceProvider = BuildServiceProvider();

        var manager = serviceProvider.GetRequiredService<Services.GuardianGaze>();
        try
        {
            var results = await manager.RunAllAsync();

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
            .AddSingleton<Services.GuardianGaze>()

            // --== EYES ==-- //
            .AddSingleton<IGuardianEye, FirstEnergyGuardianEye>()
            .AddSingleton<IGuardianEye, ExampleGuardianEye>()
            .AddSingleton<IGuardianEye, FamilyMobileGuardianEye>()

            // --== FINALIZE ==-- //
            .BuildServiceProvider();

        return serviceProvider;
    }

    // --== MCP SERVER MODE (stdio; this is what Claude/other MCP clients launch) ==-- //

    private static async Task RunMcpServerAsync()
    {
        // No console sink here: stdout is the MCP transport, so only File + Seq logging is safe.
        ConfigureSerilog(includeConsoleSink: false);

        var builder = Host.CreateApplicationBuilder();
        builder.Configuration
            .AddUserSecrets(Assembly.GetExecutingAssembly())
            .AddBitwarden(BitwardenItems);

        builder.Logging.ClearProviders();
        builder.Logging.AddSerilog();

        builder.Services
            // --== ORCHESTRATOR ==-- //
            .AddSingleton<Services.GuardianGaze>()

            // --== EYES ==-- //
            .AddSingleton<IGuardianEye, FirstEnergyGuardianEye>()
            .AddSingleton<IGuardianEye, ExampleGuardianEye>()
            .AddSingleton<IGuardianEye, FamilyMobileGuardianEye>();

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

    // Bitwarden vault item names - edit these if yours are named differently.
    private static readonly BitwardenItemMapping[] BitwardenItems =
    [
        new("FirstEnergy", "FirstEnergy:Username", "FirstEnergy:Password"),
        new("Family Mobile", "FamilyMobile:PhoneNumber", "FamilyMobile:Password"),
    ];

    private static IConfiguration BuildConfiguration() =>
        new ConfigurationBuilder()
            .AddUserSecrets(Assembly.GetExecutingAssembly())
            .AddBitwarden(BitwardenItems)
            .Build();

    private static void ConfigureSerilog(bool includeConsoleSink, string path = "C:/Dev/logs/guardiangaze.log", string serverUrl = "http://localhost:5341")
    {
        // Configure Serilog
        string outputTemplate = @"[{Timestamp:HH:mm:ss} {Level:u3}] [{SourceContext}] {Message:lj}{NewLine}{Exception}";

        var loggerConfiguration = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.FromLogContext()
            .WriteTo.File(formatter: new Serilog.Formatting.Compact.RenderedCompactJsonFormatter(),
                          path,
                          rollingInterval: RollingInterval.Day)
            // If you don't have Seq installed, you can get it from https://datalust.co/download
            .WriteTo.Seq(serverUrl);

        if (includeConsoleSink)
        {
            loggerConfiguration = loggerConfiguration.WriteTo.Console(outputTemplate: outputTemplate,
                             theme: Serilog.Sinks.SystemConsole.Themes.AnsiConsoleTheme.Code);
        }

        Log.Logger = loggerConfiguration.CreateLogger();
    }
}
