using System.Globalization;
using GuardianEye.Lens.Bills.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace GuardianEye.Lens.Bills.Sources;

/// <summary>
/// Reads the current bill from FirstEnergy's "My Account" landing page.
/// </summary>
internal class FirstEnergyBillSource(
    ILogger<FirstEnergyBillSource> _logger,
    IConfiguration configuration
) : BillSourceBase("FirstEnergy")
{
    private readonly string _username =
        configuration["FirstEnergy:Username"]
        ?? throw new InvalidOperationException(
            "FirstEnergy:Username is not configured. Run: dotnet user-secrets set \"FirstEnergy:Username\" \"<value>\""
        );
    private readonly string _password =
        configuration["FirstEnergy:Password"]
        ?? throw new InvalidOperationException(
            "FirstEnergy:Password is not configured. Run: dotnet user-secrets set \"FirstEnergy:Password\" \"<value>\""
        );
    private readonly string _loginUrl =
        @"https://www.firstenergycorp.com/login/customer/oauth2/authorization/logIn";

    /// <inheritdoc/>
    public override async Task LoginAsync(IPage page)
    {
        _logger.LogInformation("Navigating to login page...");
        await page.GotoAsync(_loginUrl);

        await page.FillSafelyAsync("#signInName", _username);
        await page.FillSafelyAsync("#password", _password);
        await page.ClickSafelyAsync("#next");

        await page.WaitForSelectorAsync("#main-content-wrap");
        _logger.LogInformation("Login complete!");
    }

    /// <inheritdoc/>
    public override async Task<BillReport> FetchBillDataAsync(IPage page)
    {
        _logger.LogInformation("Fetching bill data...");

        // The Current Bill card on the account landing page carries the amount due and due date.
        var amountText = await page.InnerTextAsync(".overview-amount-wrapper .overview-amount");
        var dueDateText = await page.InnerTextAsync(".overview-amount-wrapper .standard-text b");

        // Never report a successful $0 balance when the page layout or value parsing has changed.
        if (
            !decimal.TryParse(
                amountText.Trim(),
                NumberStyles.Currency,
                CultureInfo.GetCultureInfo("en-US"),
                out var amount
            )
        )
        {
            throw new InvalidOperationException(
                "FirstEnergy returned an amount that could not be parsed."
            );
        }

        if (
            !DateTime.TryParse(
                dueDateText.Trim(),
                CultureInfo.GetCultureInfo("en-US"),
                DateTimeStyles.AllowWhiteSpaces,
                out var dueDate
            )
        )
        {
            throw new InvalidOperationException(
                "FirstEnergy returned a due date that could not be parsed."
            );
        }

        return new BillReport
        {
            Name = "FirstEnergy",
            AmountDue = amount,
            DueDate = dueDate,
            PaymentUrl =
                @"https://www.firstenergycorp.com/my_account/pay_my_bill/credit_card_payment.html",
            Success = true,
            Message = "Fetched successfully",
        };
    }
}
