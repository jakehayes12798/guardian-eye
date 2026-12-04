using GuardianEye.Lens.Bills.Models;
using Microsoft.Playwright;

namespace GuardianEye.Lens.Bills.Interfaces;

/// <summary>
/// Reads billing information for one provider: logging into its site and fetching the current bill.
/// </summary>
public interface IBillSource
{
    /// <summary>
    /// Logs into the provider's site using the given page.
    /// </summary>
    /// <param name="page">The <see cref="IPage">IPage</see> to perform the login on.</param>
    Task LoginAsync(IPage page);

    /// <summary>
    /// Fetches the current bill from the provider's site using the given, already-logged-in page.
    /// </summary>
    /// <param name="page">The <see cref="IPage">IPage</see> to read bill data from.</param>
    /// <returns>A <see cref="BillReport">BillReport</see> describing the fetched bill, or the failure.</returns>
    Task<BillReport> FetchBillDataAsync(IPage page);
}
