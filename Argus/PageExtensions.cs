using Microsoft.Playwright;
using System;
using System.Collections.Generic;
using System.Text;

namespace Argus;

public static class PageExtensions
{
    public static async Task FillSafelyAsync(
        this IPage page,
        string selector,
        string value,
        int timeoutMs = 30000)
    {
        await page.WaitForSelectorAsync(selector, new()
        {
            Timeout = timeoutMs,
            State = WaitForSelectorState.Visible
        });

        await page.FillAsync(selector, value);
    }

    public static async Task ClickSafelyAsync(
        this IPage page,
        string selector,
        int timeoutMs = 30000)
    {
        await page.WaitForSelectorAsync(selector, new()
        {
            Timeout = timeoutMs,
            State = WaitForSelectorState.Visible
        });

        await page.ClickAsync(selector);
    }
}