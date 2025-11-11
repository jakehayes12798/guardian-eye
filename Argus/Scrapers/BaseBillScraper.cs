using Argus.Interfaces;
using Argus.Models;
using Microsoft.Playwright;

namespace Argus.Scrapers;

/// <summary>
/// Provides a base implementation for bill scrapers that interact with web pages to retrieve billing information.
/// </summary>
/// <remarks>This abstract class defines the core contract for bill scraping operations, including login and bill
/// data retrieval. Derived classes should implement the required methods to support specific bill sources. The class
/// includes protected logging utilities for informational and error messages, which can assist in debugging and
/// monitoring scraper activity.</remarks>
public abstract class BaseBillScraper : IBillScraper
{
    protected string _name;

    protected BaseBillScraper(string name) => _name = name;

    public abstract Task LoginAsync(IPage page);
    public abstract Task<BillRecord> FetchBillDataAsync(IPage page);

    protected void LogInfo(string message) => Console.WriteLine($"[{_name}] {message}");
    protected void LogError(string message) => Console.WriteLine($"[{_name} ERROR] {message}");
}
