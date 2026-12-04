using Microsoft.Playwright;

namespace GuardianEye.Lens.Bills;

/// <summary>
/// Playwright <see cref="IPage">IPage</see> helpers used by bill sources.
/// </summary>
public static class PageExtensions
{
    /// <summary>
    /// Waits for the element matching the specified selector to become visible, then fills it with the provided value.
    /// </summary>
    /// <remarks>If the element does not become visible within the specified timeout, the operation will fail
    /// with an exception. This method is useful for ensuring that the element is interactable before attempting to fill
    /// it.</remarks>
    /// <param name="page">The page instance on which to perform the operation.</param>
    /// <param name="selector">A selector that identifies the element to fill. The method waits for this element to become visible before
    /// filling.</param>
    /// <param name="value">The value to enter into the element specified by the selector.</param>
    /// <param name="timeoutMs">The maximum time, in milliseconds, to wait for the element to become visible. Defaults to 30,000 milliseconds.</param>
    /// <returns>A task that represents the asynchronous fill operation.</returns>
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

    /// <summary>
    /// Waits for the specified element to become visible on the page and then performs a click operation
    /// asynchronously.
    /// </summary>
    /// <remarks>This method ensures that the element is visible before attempting to click it, reducing the
    /// likelihood of errors due to elements not being ready for interaction.</remarks>
    /// <param name="page">The page instance on which to perform the wait and click actions. Cannot be null.</param>
    /// <param name="selector">A selector string that identifies the element to wait for and click. Cannot be null or empty.</param>
    /// <param name="timeoutMs">The maximum time, in milliseconds, to wait for the element to become visible before timing out. Defaults to
    /// 30,000 milliseconds.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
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
