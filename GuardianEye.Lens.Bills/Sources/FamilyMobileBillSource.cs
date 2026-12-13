using System.Globalization;
using GuardianEye.Lens.Bills.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace GuardianEye.Lens.Bills.Sources;

/// <summary>
/// Reads the current bill from Family Mobile's account portal.
/// </summary>
/// <remarks>As of this writing, Family Mobile's login page sits behind an Imperva bot-detection challenge that
/// blocks the real login form from loading. This source's logic is left as-is rather than engineered around that
/// protection; expect <see cref="FetchBillDataAsync">FetchBillDataAsync</see> to fail until that changes on
/// Family Mobile's side.</remarks>
internal class FamilyMobileBillSource(
    ILogger<FamilyMobileBillSource> _logger,
    IConfiguration configuration
) : BillSourceBase("FamilyMobile")
{
    private readonly string loginUrl = @"https://www.myfamilymobile.com/accountrecovery";
    private string phoneNumber => RequireSetting(configuration, "FamilyMobile:PhoneNumber");
    private string password => RequireSetting(configuration, "FamilyMobile:Password");
    private readonly string billPayUrl = @"https://www.myfamilymobile.com/checkout";

    /// <inheritdoc/>
    public override async Task LoginAsync(IPage page)
    {
        _logger.LogInformation("Initializing login for FamilyMobile...");
        await page.GotoAsync(loginUrl, new PageGotoOptions { Timeout = 30000 });
        await page.FillSafelyAsync("#createac-device", phoneNumber);
        await page.ClickSafelyAsync("#btn_continue25");
        await page.FillSafelyAsync("#password", password);
        await page.ClickSafelyAsync("#btn_login");
        _logger.LogInformation("Login submitted for FamilyMobile.");
    }

    /// <inheritdoc/>
    public override async Task<BillReport> FetchBillDataAsync(IPage page)
    {
        _logger.LogInformation("Fetching bill data...");

        var amountText = await page.Locator("div[tf-class='12-3-3-3'] strong.ng-binding")
            .InnerTextAsync();
        if (
            !decimal.TryParse(
                amountText.Trim(),
                NumberStyles.Currency,
                CultureInfo.GetCultureInfo("en-US"),
                out var amountDue
            )
        )
        {
            throw new BillRefreshException(
                "Family Mobile returned an amount that could not be parsed. Check the provider portal for a format change and retry."
            );
        }

        var dueDateText = await page.Locator("div[tf-class='12-6-6-6'] strong.ng-binding")
            .InnerTextAsync();
        if (
            !DateTime.TryParse(
                dueDateText.Trim(),
                CultureInfo.GetCultureInfo("en-US"),
                DateTimeStyles.AllowWhiteSpaces,
                out var dueDate
            )
        )
        {
            throw new BillRefreshException(
                "Family Mobile returned a due date that could not be parsed. Check the provider portal for a format change and retry."
            );
        }

        return new BillReport
        {
            Name = _name,
            AmountDue = amountDue,
            DueDate = dueDate,
            PaymentUrl = billPayUrl,
            Success = true,
            Message = "Fetched successfully",
        };
    }
}
