using GuardianEye.Data;
using GuardianEye.Lens.Health.Tools;

namespace GuardianEye.Tests;

/// <summary>Authorization for the household and activity views, using the same tools as remote clients.</summary>
[Collection("db")]
public sealed class MobileHouseholdTests(DbFixture fx)
{
    /// <summary>Only current guardians may inspect a child's shares and activity.</summary>
    [DbFact]
    public async Task Only_current_guardians_see_shares_and_activity()
    {
        var guardian = fx.NewPerson();

        var tools = fx.Get<HealthTools>();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        foreach (var offset in new[] { -1, 0, 1 })
        {
            var child = fx.NewPerson();
            var reader = fx.NewPerson();
            await using var core = fx.Core();
            core.Guardianships.Add(
                new Guardianship
                {
                    HouseholdId = fx.HouseholdId,
                    GuardianId = guardian.Id,
                    ChildId = child.Id,
                    StartsOn = today.AddDays(offset),
                    EndsOn = today.AddDays(offset),
                }
            );
            await core.SaveChangesAsync();
            using (DbFixture.As(child.Login))
                await tools.ShareHealthData(reader.Name);
            using (DbFixture.As(reader.Login))
                await tools.SearchHealthRecords(child.Name);
            using (DbFixture.As(guardian.Login))
            {
                Assert.Equal(offset == 0, (await tools.GetHealthAccessLog()).Contains(child.Name));
                Assert.Equal(offset == 0, (await tools.ListHealthShares()).Contains(reader.Name));
            }
        }
    }
}
