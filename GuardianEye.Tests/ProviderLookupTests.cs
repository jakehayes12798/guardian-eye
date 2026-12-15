using GuardianEye.Lens.Health;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Tests;

/// <summary>Finding the provider a caller means by id, exact name, or a name that differs only in punctuation, and what a near miss reports. Fixtures are synthetic.</summary>
[Collection("db")]
public class ProviderLookupTests(DbFixture fx)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private async Task<Provider> NewProvider(string name, string sensitivity = Sensitivity.Standard)
    {
        await using var db = fx.Health();
        var p = new Provider
        {
            HouseholdId = fx.HouseholdId,
            Name = name,
            Kind = "Health system (test fixture)",
            DefaultSensitivity = sensitivity,
        };
        db.Providers.Add(p);
        await db.SaveChangesAsync();
        return p;
    }

    private async Task<Provider> Find(string? identifier)
    {
        await using var db = fx.Health();
        return await ProviderLookup.RequireAsync(db, fx.HouseholdId, identifier);
    }

    [DbFact]
    public async Task A_provider_is_found_by_its_id_or_by_its_name_in_any_case()
    {
        var provider = await NewProvider($"Lookup Clinic {Tag()}");

        Assert.Equal(provider.Id, (await Find(provider.Name.ToUpperInvariant())).Id);
        Assert.Equal(provider.Id, (await Find($"  {provider.Name} ")).Id);
        Assert.Equal(provider.Id, (await Find(provider.Id.ToString())).Id);
    }

    [DbFact]
    public async Task A_name_that_differs_only_in_spacing_and_punctuation_is_found()
    {
        var tag = Tag();
        var provider = await NewProvider($"Axess Pointe, Inc. {tag}");

        Assert.Equal(provider.Id, (await Find($"axess-pointe inc {tag}")).Id);
    }

    [DbFact]
    public async Task A_near_miss_is_never_chosen_but_the_error_lists_close_matches_with_their_ids()
    {
        var provider = await NewProvider($"Axess Pointe Community Health {Tag()}");

        var error = await Assert.ThrowsAsync<HealthToolException>(() =>
            Find("AxxessPoint Community Health")
        );

        Assert.Contains("AxxessPoint Community Health", error.Message);
        Assert.Contains(provider.Name, error.Message);
        Assert.Contains(provider.Id.ToString(), error.Message);
        Assert.Contains("Ask the person which one they mean", error.Message);
        Assert.Contains("add_health_provider", error.Message);
    }

    [DbFact]
    public async Task A_name_with_nothing_similar_says_so_and_points_to_the_provider_list()
    {
        var error = await Assert.ThrowsAsync<HealthToolException>(() =>
            Find("Zzqxv Nonexistent Organization")
        );

        Assert.Contains("none has a similar name", error.Message);
        Assert.Contains("list_health_providers", error.Message);
        Assert.Contains("nameContains", error.Message);
    }

    [DbFact]
    public async Task A_sensitive_provider_is_never_offered_as_a_close_match()
    {
        var tag = Tag();
        await NewProvider($"Quillfeather Psychiatry {tag}", Sensitivity.Sensitive);

        var error = await Assert.ThrowsAsync<HealthToolException>(() =>
            Find("Quillfeather Psychiatri")
        );

        Assert.DoesNotContain("Quillfeather", error.Message.Replace("Quillfeather Psychiatri", ""));
        Assert.Contains("none has a similar name", error.Message);
    }

    [DbFact]
    public async Task Two_providers_with_the_same_normalized_name_must_be_chosen_by_id()
    {
        var tag = Tag();
        var first = await NewProvider($"Dup Clinic-{tag}");
        var second = await NewProvider($"Dup Clinic {tag}");

        var error = await Assert.ThrowsAsync<HealthToolException>(() =>
            Find($"dup clinic {tag}".ToUpperInvariant().Replace(" ", "_"))
        );

        Assert.Contains("More than one provider", error.Message);
        Assert.Contains(first.Id.ToString(), error.Message);
        Assert.Contains(second.Id.ToString(), error.Message);
        Assert.Contains("merge_health_providers", error.Message);
        Assert.Equal(first.Id, (await Find(first.Id.ToString())).Id);
    }

    [DbFact]
    public async Task A_blank_name_or_an_unknown_id_is_refused_with_the_next_step()
    {
        var blank = await Assert.ThrowsAsync<HealthToolException>(() => Find("  "));
        Assert.Contains("exact name or id", blank.Message);

        var id = Guid.NewGuid();
        var unknown = await Assert.ThrowsAsync<HealthToolException>(() => Find(id.ToString()));
        Assert.Contains(id.ToString(), unknown.Message);
        Assert.Contains("list_health_providers", unknown.Message);
    }
}
