using Argus.Interfaces;
using Argus.Models;
using Argus.Scrapers;
using Microsoft.Playwright;

namespace Argus.Services;

public class ScraperManager
{
    public async Task<List<BillRecord>> RunAllAsync()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = false });
        var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();

        var scrapers = new List<IBillScraper>
        {
            new ExampleBillScraper(),
            new FirstEnergyScraper(),
            // later: new ElectricBillScraper(), new InternetBillScraper(), etc.
        };

        var results = new List<BillRecord>();

        foreach (IBillScraper scraper in scrapers)
        {
            try
            {
                await scraper.LoginAsync(page);
                var record = await scraper.FetchBillDataAsync(page);
                results.Add(record);
            }
            catch (Exception ex)
            {
                results.Add(new BillRecord
                {
                    Name = scraper.GetType().Name,
                    Success = false,
                    Message = ex.Message
                });
            }
        }

        return results;
    }
}