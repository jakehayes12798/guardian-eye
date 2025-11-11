using Argus.Services;

namespace Argus;

class Program
{

    public static async Task Main(string[] args)
    {
        Console.WriteLine("Starting Bill Scraper...");

        var manager = new ScraperManager();
        var results = await manager.RunAllAsync();

        Console.WriteLine("\n--- RESULTS ---");
        foreach (var bill in results)
        {
            Console.WriteLine($"{bill.Name}: ${bill.AmountDue} due {bill.DueDate:d} - {bill.Message}");
        }
    }
}