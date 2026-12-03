using GuardianGaze.Models;
using GuardianGaze.Scrapers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using System.Globalization;

namespace GuardianGaze.GuardianEyes
{
    internal class FamilyMobileGuardianEye(ILogger<FamilyMobileGuardianEye> _logger, IConfiguration configuration) : GuardianEyeBase("FamilyMobile")
    {
        private readonly string loginUrl = @"https://www.myfamilymobile.com/accountrecovery";
        private readonly string phoneNumber = configuration["FamilyMobile:PhoneNumber"]
            ?? throw new InvalidOperationException("FamilyMobile:PhoneNumber is not configured. Run: dotnet user-secrets set \"FamilyMobile:PhoneNumber\" \"<value>\"");
        private readonly string password = configuration["FamilyMobile:Password"]
            ?? throw new InvalidOperationException("FamilyMobile:Password is not configured. Run: dotnet user-secrets set \"FamilyMobile:Password\" \"<value>\"");
        private readonly string billPayUrl = @"https://www.myfamilymobile.com/checkout";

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

        public override async Task<GuardianEyeReport> FetchBillDataAsync(IPage page)
        {
            _logger.LogInformation("Fetching bill data...");

            var amountText = await page.Locator("div[tf-class='12-3-3-3'] strong.ng-binding").InnerTextAsync();
            if (!decimal.TryParse(
                    amountText.Trim(),
                    NumberStyles.Currency,
                    CultureInfo.GetCultureInfo("en-US"),
                    out var amountDue))
            {
                throw new InvalidOperationException("Family Mobile returned an amount that could not be parsed.");
            }

            var dueDateText = await page.Locator("div[tf-class='12-6-6-6'] strong.ng-binding").InnerTextAsync();
            if (!DateTime.TryParse(
                    dueDateText.Trim(),
                    CultureInfo.GetCultureInfo("en-US"),
                    DateTimeStyles.AllowWhiteSpaces,
                    out var dueDate))
            {
                throw new InvalidOperationException("Family Mobile returned a due date that could not be parsed.");
            }

            return new GuardianEyeReport
            {
                Name = _name,
                AmountDue = amountDue,
                DueDate = dueDate,
                PaymentUrl = billPayUrl,
                Success = true,
                Message = "Fetched successfully"
            };
        }
    }
}