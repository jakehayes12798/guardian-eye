using GuardianGaze.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using System.Globalization;

namespace GuardianGaze.Scrapers;

internal class FirstEnergyGuardianEye(ILogger<FirstEnergyGuardianEye> _logger, IConfiguration configuration) : GuardianEyeBase("FirstEnergy")
{
    private readonly string _username = configuration["FirstEnergy:Username"]
        ?? throw new InvalidOperationException("FirstEnergy:Username is not configured. Run: dotnet user-secrets set \"FirstEnergy:Username\" \"<value>\"");
    private readonly string _password = configuration["FirstEnergy:Password"]
        ?? throw new InvalidOperationException("FirstEnergy:Password is not configured. Run: dotnet user-secrets set \"FirstEnergy:Password\" \"<value>\"");
    private readonly string _loginUrl = @"https://www.firstenergycorp.com/login/customer/oauth2/authorization/logIn";
    private readonly string _billPayUrl = @"https://www.firstenergycorp.com/my_account/pay_my_bill.html";

    public override async Task LoginAsync(IPage page)
    {
        _logger.LogInformation("Navigating to login page...");
        await page.GotoAsync(_loginUrl);

        await page.FillSafelyAsync("#signInName", _username);

        await page.FillSafelyAsync("#password", _password);

        await page.ClickSafelyAsync("#next");

        // Wait until a known element appears
        await page.WaitForSelectorAsync("#main-content-wrap");
        _logger.LogInformation("Login complete!");
    }

    public override async Task<GuardianEyeReport> FetchBillDataAsync(IPage page)
    {
        _logger.LogInformation("Fetching bill data...");

        await page.GotoAsync(_billPayUrl);

        var amountText = await page.InnerTextAsync(".amount-due-wrapper div:has(span:has-text('Minimum Amount Due')) p.metric-number-2");
        var dueDateText = await page.InnerTextAsync(".due-date-wrapper p.metric-number-2");

        // Convert strings to proper types
        decimal.TryParse(amountText.Replace("$", "").Replace(",", ""), out var amount);
        DateTime.TryParse(dueDateText, provider: CultureInfo.InvariantCulture, out var dueDate);

        return new GuardianEyeReport
        {
            Name = "FirstEnergy",
            AmountDue = amount,
            DueDate = dueDate,
            PaymentUrl = @"https://www.firstenergycorp.com/my_account/pay_my_bill/credit_card_payment.html",
            Success = true,
            Message = "Fetched successfully"
        };
    }
}