using GuardianEye.Lens.Bills.Interfaces;
using GuardianEye.Lens.Bills.Models;
using GuardianEye.Lens.Bills.Sources;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using Npgsql;

namespace GuardianEye.Lens.Bills.Services;

/// <summary>Runs the configured sources and makes their stored observations available during a failed refresh.</summary>
public class BillsOrchestrator(
    IEnumerable<IBillSource> sources,
    ILogger<BillsOrchestrator> logger,
    IConfiguration configuration,
    BillHistory history
)
{
    private readonly bool _headless = configuration.GetValue(
        "GuardianEye:Lens:Bills:Headless",
        true
    );
    private readonly int _maxConcurrency = Math.Clamp(
        configuration.GetValue("GuardianEye:Lens:Bills:MaxConcurrency", 2),
        1,
        8
    );

    /// <summary>Refreshes all configured providers and returns stored values for unavailable ones.</summary>
    public Task<List<BillReport>> RunAllAsync() => RunAllAsync(Playwright.CreateAsync);

    internal async Task<List<BillReport>> RunAllAsync(Func<Task<IPlaywright>> startPlaywright)
    {
        var configured = sources.ToList();
        using var semaphore = new SemaphoreSlim(_maxConcurrency);
        try
        {
            using var playwright = await startPlaywright();
            await using var browser = await playwright.Chromium.LaunchAsync(
                new() { Headless = _headless }
            );
            var results = await Task.WhenAll(
                configured.Select(async source =>
                {
                    await semaphore.WaitAsync();
                    try
                    {
                        return await ApplyHistoryAsync(source, await FetchAsync(browser, source));
                    }
                    finally
                    {
                        semaphore.Release();
                    }
                })
            );
            return results.ToList();
        }
        catch (PlaywrightException ex)
        {
            logger.LogWarning("Could not start the bill browser ({ErrorType}).", ex.GetType().Name);
            var results = await Task.WhenAll(
                configured.Select(source =>
                    ApplyHistoryAsync(
                        source,
                        Unavailable(
                            source,
                            "The billing browser could not start. Check the Playwright Chromium installation and retry."
                        )
                    )
                )
            );
            return results.ToList();
        }
    }

    private async Task<BillReport> FetchAsync(IBrowser browser, IBillSource source)
    {
        var phase = "login";
        try
        {
            await using var context = await browser.NewContextAsync();
            var page = await context.NewPageAsync();
            await source.LoginAsync(page);
            phase = "bill data retrieval";
            return await source.FetchBillDataAsync(page);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Only provider exceptions with explicitly authored static details are safe to surface.
            var cause = ex is BillRefreshException known
                ? known.Message
                : $"The provider failed during {phase} ({ex.GetType().Name}). Verify portal access or review the provider integration, then retry.";
            logger.LogWarning(
                "Bill refresh failed for {Source}: {Cause}",
                source.GetType().Name,
                cause
            );
            return Unavailable(source, cause);
        }
    }

    private async Task<BillReport> ApplyHistoryAsync(IBillSource source, BillReport result)
    {
        try
        {
            return await history.ApplyAsync(source.GetType().Name, result);
        }
        catch (NpgsqlException ex)
        {
            logger.LogWarning(
                "Bill history unavailable for {Source} ({ErrorCode}).",
                source.GetType().Name,
                ex.SqlState ?? ex.GetType().Name
            );
            result.Message +=
                " PostgreSQL bill history is unavailable. Check the Bills database connection and run the Bills Lens with --migrate if the schema is missing.";
            return result;
        }
    }

    private static BillReport Unavailable(IBillSource source, string message) =>
        new()
        {
            Name = source.GetType().Name,
            Success = false,
            Message = message,
        };
}
