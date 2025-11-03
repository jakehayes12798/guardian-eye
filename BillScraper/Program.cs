using BillTracker.Services;

var manager = new ScraperManager();
var results = await manager.RunAllAsync();

Console.WriteLine("\n--- RESULTS ---");
foreach (var bill in results)
{
    Console.WriteLine($"{bill.Name}: ${bill.AmountDue} due {bill.DueDate:d} - {bill.Message}");
}