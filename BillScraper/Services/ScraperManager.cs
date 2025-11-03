using BillScraper.Interfaces;
using BillTracker.Models;
using BillTracker.Scrapers;
using Microsoft.Playwright;

namespace BillTracker.Services;

public class ScraperManager
{
    public async Task<List<BillRecord>> RunAllAsync()
    {
        using IPlaywright? playwright = await Playwright.CreateAsync();
        await using IBrowser? browser = await playwright.Chromium.LaunchAsync(new() { Headless = false });
        IBrowserContext? context = await browser.NewContextAsync();
        IPage? page = await context.NewPageAsync();

        var scrapers = new List<IBillScraper>
        {
            new ExampleBillScraper()
            // later: new ElectricBillScraper(), new InternetBillScraper(), etc.
        };

        List<BillRecord>? results = new List<BillRecord>();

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