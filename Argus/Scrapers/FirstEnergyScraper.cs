using Argus.Models;
using Microsoft.Playwright;

namespace Argus.Scrapers;

internal class FirstEnergyScraper : BaseBillScraper
{
    public FirstEnergyScraper() : base("FirstEnergy") { }


    private readonly string _username = "REDACTED-USERNAME";
    private readonly string _password = "REDACTED-PASSWORD";
    private readonly string _loginUrl = @"https://www.firstenergycorp.com/login/customer/oauth2/authorization/logIn";
    private readonly string _billPayUrl = @"https://www.firstenergycorp.com/my_account/pay_my_bill.html";

    public override async Task LoginAsync(IPage page)
    {
        LogInfo("Navigating to login page...");
        await page.GotoAsync(_loginUrl);

        await page.FillAsync("#signInName", _username);
        await page.FillAsync("#password", _password);
        await page.ClickAsync("#next");

        // Wait until a known element appears
        await page.WaitForSelectorAsync("#main-content-wrap");
        LogInfo("Login complete!");
    }

    public override async Task<BillRecord> FetchBillDataAsync(IPage page)
    {
        LogInfo("Fetching bill data...");

        await page.GotoAsync(_billPayUrl);

        var amountText = await page.InnerTextAsync(".amount-due-wrapper div:has(span:has-text('Minimum Amount Due')) p.metric-number-2");
        var dueDateText = await page.InnerTextAsync(".due-date-wrapper p.metric-number-2");

        // Convert strings to proper types
        decimal.TryParse(amountText.Replace("$", "").Replace(",", ""), out var amount);
        DateTime.TryParse(dueDateText, out var dueDate);

        return new BillRecord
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
