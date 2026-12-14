using Serilog;
using Serilog.Events;

namespace GuardianEye.Core.Logging;

/// <summary>
/// Configures the shared Serilog pipeline (file + Seq, optionally console) used by every Lens.
/// </summary>
public static class SerilogSetup
{
    /// <summary>
    /// True for ASP.NET request lines whose query string carries a one-use credential. The portal returns its authorization
    /// code and state to <c>/health-systems/callback</c>; the Plaid link page carries a one-use state in <c>/plaid/link</c>.
    /// Drop those lines from every sink; the handlers log safe outcome details separately.
    /// </summary>
    public static bool CarriesSignInSecrets(LogEvent logEvent) =>
        logEvent.Properties.TryGetValue("Path", out var path)
        && path is ScalarValue { Value: string p }
        && (
            p.StartsWith("/health-systems/callback", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("/plaid/", StringComparison.OrdinalIgnoreCase)
        )
        && logEvent.Properties.TryGetValue("QueryString", out var query)
        && query is ScalarValue { Value: string { Length: > 0 } };

    /// <summary>
    /// Builds and installs <see cref="Log.Logger">Log.Logger</see>.
    /// </summary>
    /// <param name="includeConsoleSink">Whether to also log to the console. Must be false in MCP stdio server
    /// mode, since stdout is the MCP transport.</param>
    /// <param name="path">The log file path.</param>
    /// <param name="serverUrl">The Seq server URL. If you don't have Seq installed, get it from
    /// https://datalust.co/download.</param>
    public static void Configure(
        bool includeConsoleSink,
        string path,
        string serverUrl = "http://localhost:5341",
        LogEventLevel minimumLevel = LogEventLevel.Debug,
        bool quietFrameworkCategories = false
    )
    {
        string outputTemplate =
            @"[{Timestamp:HH:mm:ss} {Level:u3}] [{SourceContext}] {Message:lj}{NewLine}{Exception}";

        var loggerConfiguration = new LoggerConfiguration().MinimumLevel.Is(minimumLevel);
        if (quietFrameworkCategories)
        {
            loggerConfiguration.MinimumLevel.Override(
                "Microsoft.AspNetCore",
                LogEventLevel.Warning
            );
            loggerConfiguration.MinimumLevel.Override(
                "Microsoft.EntityFrameworkCore.Database.Command",
                LogEventLevel.Warning
            );
        }

        loggerConfiguration = loggerConfiguration
            .Enrich.FromLogContext()
            .Filter.ByExcluding(CarriesSignInSecrets)
            .WriteTo.File(
                formatter: new Serilog.Formatting.Compact.RenderedCompactJsonFormatter(),
                path,
                rollingInterval: RollingInterval.Day
            )
            .WriteTo.Seq(serverUrl);

        if (includeConsoleSink)
        {
            loggerConfiguration = loggerConfiguration.WriteTo.Console(
                outputTemplate: outputTemplate,
                theme: Serilog.Sinks.SystemConsole.Themes.AnsiConsoleTheme.Code
            );
        }

        Log.Logger = loggerConfiguration.CreateLogger();
    }
}
