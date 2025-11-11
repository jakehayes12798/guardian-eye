using Argus.Models;
using Microsoft.Playwright;

namespace Argus.Scrapers;

public class ExampleBillScraper : BaseBillScraper
{
    public ExampleBillScraper() : base("Example") { }

    public override async Task LoginAsync(IPage page)
    {
        // Pretend login
        Console.WriteLine("[Example] Logging in...");
        await Task.Delay(1000); // simulate wait
        Console.WriteLine("[Example] Logged in!");
    }

    public override async Task<BillRecord> FetchBillDataAsync(IPage page)
    {
        Console.WriteLine("[Example] Fetching bill data...");
        await Task.Delay(1000);

        // Return dummy data
        return new BillRecord
        {
            Name = "Example Co.",
            AmountDue = 42.50m,
            DueDate = DateTime.Now.AddDays(5),
            PaymentUrl = "https://example.com/pay",
            Success = true,
            Message = "Fetched successfully"
        };
    }
}