using Serilog;

namespace GuardianEye.Core.Logging;

/// <summary>
/// Configures the shared Serilog pipeline (file + Seq, optionally console) used by every Lens.
/// </summary>
public static class SerilogSetup
{
    /// <summary>
    /// Builds and installs <see cref="Log.Logger">Log.Logger</see>.
    /// </summary>
    /// <param name="includeConsoleSink">Whether to also log to the console. Must be false in MCP stdio server
    /// mode, since stdout is the MCP transport.</param>
    /// <param name="path">The log file path.</param>
    /// <param name="serverUrl">The Seq server URL. If you don't have Seq installed, get it from
    /// https://datalust.co/download.</param>
    public static void Configure(bool includeConsoleSink, string path, string serverUrl = "http://localhost:5341")
    {
        string outputTemplate = @"[{Timestamp:HH:mm:ss} {Level:u3}] [{SourceContext}] {Message:lj}{NewLine}{Exception}";

        var loggerConfiguration = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.FromLogContext()
            .WriteTo.File(formatter: new Serilog.Formatting.Compact.RenderedCompactJsonFormatter(),
                          path,
                          rollingInterval: RollingInterval.Day)
            .WriteTo.Seq(serverUrl);

        if (includeConsoleSink)
        {
            loggerConfiguration = loggerConfiguration.WriteTo.Console(outputTemplate: outputTemplate,
                             theme: Serilog.Sinks.SystemConsole.Themes.AnsiConsoleTheme.Code);
        }

        Log.Logger = loggerConfiguration.CreateLogger();
    }
}
