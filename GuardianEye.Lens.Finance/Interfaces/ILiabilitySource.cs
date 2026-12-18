using GuardianEye.Lens.Finance.Models;

namespace GuardianEye.Lens.Finance.Interfaces;

/// <summary>Extracts reported accounts from a source snapshot without estimating missing values.</summary>
/// <typeparam name="TSnapshot">The source's confirmed snapshot format.</typeparam>
public interface ILiabilitySource<in TSnapshot>
{
    /// <summary>Reads the accounts and values supplied by this snapshot in source order.</summary>
    /// <param name="snapshot">The confirmed snapshot to read.</param>
    /// <returns>Reported accounts, including accounts with partial values.</returns>
    IReadOnlyList<ReportedLiability> Read(TSnapshot snapshot);
}
