using GuardianGaze.Interfaces;
using GuardianGaze.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace GuardianGaze.Scrapers;

/// <summary>
/// Provides a base implementation for bill scrapers that interact with web pages to retrieve billing information.
/// </summary>
/// <remarks>This abstract class defines the core contract for bill scraping operations, including login and bill
/// data retrieval. Derived classes should implement the required methods to support specific bill sources. The class
/// includes protected logging utilities for informational and error messages, which can assist in debugging and
/// monitoring scraper activity.</remarks>
public abstract class GuardianEyeBase(string scraperName) : IGuardianEye
{
    protected string _name = scraperName;

    public abstract Task LoginAsync(IPage page);

    public abstract Task<GuardianEyeReport> FetchBillDataAsync(IPage page);
}