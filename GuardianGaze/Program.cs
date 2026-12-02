using GuardianGaze.GuardianEyes;
using GuardianGaze.Interfaces;
using GuardianGaze.Scrapers;
using GuardianGaze.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using Serilog;
using Serilog.Configuration;
using System;

namespace GuardianGaze;

internal static class Program
{
    public static async Task Main(string[] args)
    {
        Console.WriteLine("Starting Bill Scraper...");

        ConfigureSerilog();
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

    private static void ConfigureSerilog(string path = "C:/Dev/logs/guardiangaze.log", string serverUrl = "http://localhost:5341")
    {
        // Configure Serilog
        string outputTemplate = @"[{Timestamp:HH:mm:ss} {Level:u3}] [{SourceContext}] {Message:lj}{NewLine}{Exception}";

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.FromLogContext()
            .WriteTo.Console(outputTemplate: outputTemplate,
                             theme: Serilog.Sinks.SystemConsole.Themes.AnsiConsoleTheme.Code)
            .WriteTo.File(formatter: new Serilog.Formatting.Compact.RenderedCompactJsonFormatter(),
                          path,
                          rollingInterval: RollingInterval.Day)
            // If you don't have Seq installed, you can get it from https://datalust.co/download
            .WriteTo.Seq(serverUrl)
            .CreateLogger();
    }

    private static ServiceProvider BuildServiceProvider()
    {
        var serviceProvider = new ServiceCollection()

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
}