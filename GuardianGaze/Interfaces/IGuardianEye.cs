using GuardianGaze.Models;
using Microsoft.Playwright;

namespace GuardianGaze.Interfaces;

public interface IGuardianEye
{
    Task LoginAsync(IPage page);

    Task<GuardianEyeReport> FetchBillDataAsync(IPage page);
}