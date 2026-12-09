using GuardianEye.Lens.Bills.Interfaces;
using GuardianEye.Lens.Bills.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace GuardianEye.Lens.Bills.Services;

/// <summary>
/// Coordinates every bill source, manages their browser resources, and aggregates their results.
/// </summary>
public class BillsOrchestrator(
    IEnumerable<IBillSource> sources,
    ILogger<BillsOrchestrator> logger,
    IConfiguration configuration
)
{
    private readonly IEnumerable<IBillSource> _sources = sources;
    private readonly ILogger<BillsOrchestrator> _logger = logger;
    private readonly bool _headless = configuration.GetValue(
        "GuardianEye:Lens:Bills:Headless",
        true
    );
    private readonly int _maxConcurrency = Math.Clamp(
        configuration.GetValue("GuardianEye:Lens:Bills:MaxConcurrency", 2),
        1,
        8
    );

    /// <summary>
    /// Runs every configured bill source concurrently and returns their results.
    /// </summary>
    public async Task<List<BillReport>> RunAllAsync()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(
            new() { Headless = _headless }
        );
        using var semaphore = new SemaphoreSlim(_maxConcurrency);

        var tasks = _sources.Select(async source =>
        {
            await semaphore.WaitAsync();

            try
            {
                // Disposing the context also closes its page and releases per-source browser state.
                await using var context = await browser.NewContextAsync();
                var page = await context.NewPageAsync();

                _logger.LogInformation("Running {SourceName}...", source.GetType().Name);
                await source.LoginAsync(page);
                var record = await source.FetchBillDataAsync(page);
                return record;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in {SourceName}", source.GetType().Name);
                return new BillReport
                {
                    Name = source.GetType().Name,
                    Success = false,
                    Message = ex.Message,
                };
            }
            finally
            {
                _logger.LogInformation("Source {SourceName} run completed.", source.GetType().Name);
                semaphore.Release();
            }
        });

        var results = await Task.WhenAll(tasks);
        return results.ToList();
    }
}
