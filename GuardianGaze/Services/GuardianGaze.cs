using GuardianGaze.Interfaces;
using GuardianGaze.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace GuardianGaze.Services;

/// <summary>
/// Coordinates multiple bill scrapers, manages their browser resources, and aggregates their results.
/// </summary>
public class GuardianGaze(
    IEnumerable<IGuardianEye> scrapers,
    ILogger<GuardianGaze> logger,
    IConfiguration configuration)
{
    private readonly IEnumerable<IGuardianEye> _scrapers = scrapers;
    private readonly ILogger<GuardianGaze> _logger = logger;
    private readonly bool _headless = configuration.GetValue("GuardianGaze:Headless", true);
    private readonly int _maxConcurrency = Math.Clamp(configuration.GetValue("GuardianGaze:MaxConcurrency", 2), 1, 8);

    public async Task<List<GuardianEyeReport>> RunAllAsync()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = _headless });
        using var semaphore = new SemaphoreSlim(_maxConcurrency);

        var tasks = _scrapers.Select(async scraper =>
        {
            await semaphore.WaitAsync();

            try
            {
                // Disposing the context also closes its page and releases per-scraper browser state.
                await using var context = await browser.NewContextAsync();
                var page = await context.NewPageAsync();

                _logger.LogInformation("Running {ScraperName}...", scraper.GetType().Name);
                await scraper.LoginAsync(page);
                var record = await scraper.FetchBillDataAsync(page);
                return record;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in {ScraperName}", scraper.GetType().Name);
                return new GuardianEyeReport
                {
                    Name = scraper.GetType().Name,
                    Success = false,
                    Message = ex.Message
                };
            }
            finally
            {
                _logger.LogInformation("Scraper {ScraperName} run completed.", scraper.GetType().Name);
                semaphore.Release();
            }
        });

        var results = await Task.WhenAll(tasks);
        return results.ToList();
    }
}