using GuardianEye.Lens.Bills.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace GuardianEye.Lens.Bills.Sources;

/// <summary>
/// A fake bill source that always returns the same dummy bill, for exercising the pipeline without touching a
/// real site.
/// </summary>
public class ExampleBillSource(ILogger<ExampleBillSource> logger) : BillSourceBase("Example")
{
    /// <inheritdoc/>
    public override async Task LoginAsync(IPage page)
    {
        // Pretend login
        logger.LogInformation("[Example] Logging in...");
        await Task.Delay(1000); // simulate wait
        logger.LogInformation("[Example] Logged in!");
    }

    /// <inheritdoc/>
    public override async Task<BillReport> FetchBillDataAsync(IPage page)
    {
        logger.LogInformation("[Example] Fetching bill data...");
        await Task.Delay(1000);

        // Return dummy data
        return new BillReport
        {
            Name = "Example Co.",
            AmountDue = 42.50m,
            DueDate = DateTime.Now.AddDays(5),
            PaymentUrl = "https://example.com/pay",
            Success = true,
            Message = "Fetched successfully",
        };
    }
}
