using GuardianGaze.Interfaces;
using GuardianGaze.Models;
using GuardianGaze.Scrapers;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace GuardianGaze.Services;

/// <summary>
/// Coordinates the execution of multiple IGuardianEye scrapers and aggregates their results.
/// </summary>
/// <remarks>GuardianGaze manages the lifecycle of browser instances and runs all provided scrapers in parallel.
/// Logging is performed for each scraper to aid in monitoring and troubleshooting. This class is intended for scenarios
/// where multiple data sources need to be scraped concurrently and their results collected.</remarks>
/// <param name="scrapers">The collection of IGuardianEye instances to be executed. Each scraper is responsible for logging in and fetching
/// bill data from its respective source. Cannot be null.</param>
/// <param name="logger">The logger used to record informational and error messages during the scraping process. Cannot be null.</param>
public class GuardianGaze(IEnumerable<IGuardianEye> scrapers, ILogger<GuardianGaze> logger)
{
    private readonly IEnumerable<IGuardianEye> _scrapers = scrapers;
    private readonly ILogger<GuardianGaze> _logger = logger;

    public async Task<List<GuardianEyeReport>> RunAllAsync()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = false });

        var maxConcurrency = 2; // Number of scrapers to run simultaneously
        using var semaphore = new SemaphoreSlim(maxConcurrency);

        var tasks = _scrapers.Select(async scraper =>
        {
            await semaphore.WaitAsync(); // Wait until a slot is free

            try
            {
                var context = await browser.NewContextAsync();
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
                _logger.LogInformation("{ScraperName} run completed, releasing semaphore...", scraper.GetType().Name);
                semaphore.Release(); // Free the slot for the next task
            }
        }).ToList();

        // Run all in parallel
        var results = await Task.WhenAll(tasks);

        return results.ToList();
    }
}