using GuardianGaze.Models;
using GuardianGaze.Scrapers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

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
            _logger.LogInformation("Successfully logged in!");
        }

        public override async Task<GuardianEyeReport> FetchBillDataAsync(IPage page)
        {
            _logger.LogInformation("Fetching bill data...");
            var tempAmountDue = await page.Locator("div[tf-class='12-3-3-3'] strong.ng-binding").InnerTextAsync();
            decimal amountDue = Decimal.Parse(tempAmountDue.Replace("$", "").Replace(",", ""));
            string tempDueDate = await page.Locator("div[tf-class='12-6-6-6'] strong.ng-binding").InnerTextAsync();

            return new GuardianEyeReport
            {
                Name = this._name,
                AmountDue = amountDue,
                DueDate = DateTime.TryParse(tempDueDate, CultureInfo.InvariantCulture, out DateTime dueDate) ? dueDate : null,
                PaymentUrl = billPayUrl
            };
        }
    }
}