using Argus.Models;
using Microsoft.Playwright;

namespace Argus.Interfaces;

public interface IBillScraper
{
    Task LoginAsync(IPage page);

    Task<BillRecord> FetchBillDataAsync(IPage page);

}