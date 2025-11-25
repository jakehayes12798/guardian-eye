using Argus.Models;
using Microsoft.Playwright;

namespace Argus.Interfaces;

public interface IGuardianEye
{
    Task LoginAsync(IPage page);

    Task<GuardianEyeReport> FetchBillDataAsync(IPage page);
}