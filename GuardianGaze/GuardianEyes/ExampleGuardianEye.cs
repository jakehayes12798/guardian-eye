using GuardianGaze.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using Serilog.Core;

namespace GuardianGaze.Scrapers;

public class ExampleGuardianEye(ILogger<ExampleGuardianEye> logger) : GuardianEyeBase("Example")
{
    public override async Task LoginAsync(IPage page)
    {
        // Pretend login
        logger.LogInformation("[Example] Logging in...");
        await Task.Delay(1000); // simulate wait
        logger.LogInformation("[Example] Logged in!");
    }

    public override async Task<GuardianEyeReport> FetchBillDataAsync(IPage page)
    {
        logger.LogInformation("[Example] Fetching bill data...");
        await Task.Delay(1000);

        // Return dummy data
        return new GuardianEyeReport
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