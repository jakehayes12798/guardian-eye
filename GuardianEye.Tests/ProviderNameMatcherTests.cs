using GuardianEye.Lens.Health.Services;

namespace GuardianEye.Tests;

/// <summary>Provider name matching and the machine-made-name rule. Pure, no database. All names are synthetic.</summary>
public class ProviderNameMatcherTests
{
    private static ProviderCandidate Candidate(string name, string? kind = null) =>
        new(Guid.NewGuid(), name, kind);

    [Fact]
    public void Normalizing_ignores_case_spacing_and_punctuation()
    {
        Assert.Equal("axesspointeinc", ProviderNameMatcher.Normalize("Axess Pointe, Inc."));
        Assert.Equal("axesspointeinc", ProviderNameMatcher.Normalize("  AXESS-POINTE inc  "));
        Assert.Equal("", ProviderNameMatcher.Normalize("  . - "));
        Assert.Equal("", ProviderNameMatcher.Normalize(null));
    }

    [Fact]
    public void A_misspelled_name_finds_the_real_provider_and_nothing_unrelated()
    {
        var pointe = Candidate("Axess Pointe Community Health Inc.");
        var found = ProviderNameMatcher.Suggest(
            "AxxessPoint",
            [pointe, Candidate("Aultman OneChart"), Candidate("Summa Health")]
        );

        var only = Assert.Single(found);
        Assert.Equal(pointe.Id, only.Id);
    }

    [Fact]
    public void A_name_inside_a_longer_one_ranks_first_and_ties_sort_by_name()
    {
        var found = ProviderNameMatcher.Suggest(
            "aultman",
            [
                Candidate("Zeta Aultman Clinic"),
                Candidate("Aultman OneChart"),
                Candidate("Unrelated Practice"),
            ]
        );

        Assert.Equal(["Aultman OneChart", "Zeta Aultman Clinic"], found.Select(c => c.Name));
    }

    [Fact]
    public void A_one_letter_slip_in_a_short_name_still_matches()
    {
        var found = ProviderNameMatcher.Suggest("Aultmann", [Candidate("Aultman OneChart")]);

        Assert.Equal("Aultman OneChart", Assert.Single(found).Name);
    }

    [Fact]
    public void Too_short_or_unrelated_text_offers_nothing_and_the_list_is_capped()
    {
        Assert.Empty(ProviderNameMatcher.Suggest("ab", [Candidate("Abbey Clinic")]));
        Assert.Empty(ProviderNameMatcher.Suggest("", [Candidate("Abbey Clinic")]));
        Assert.Empty(ProviderNameMatcher.Suggest("Zzqxv Nowhere", [Candidate("Abbey Clinic")]));

        var many = Enumerable.Range(1, 9).Select(i => Candidate($"Valley Health {i}"));
        Assert.Equal(
            ProviderNameMatcher.MaxSuggestions,
            ProviderNameMatcher.Suggest("health", many).Count
        );
    }

    [Theory]
    [InlineData("Epic-1a2b3c4d", null)]
    [InlineData("Prov-1a2b3c4d", "")]
    [InlineData("Provider-1A2B3C4D", null)]
    [InlineData("Provider-6d040a4bfb", null)]
    [InlineData("CcdaProv-54febf23", null)]
    [InlineData("Synthetic provider 3f2504e0-4f89-11d3-9a0c-0305e82c3301", null)]
    [InlineData("Synthetic 3f2504e04f8911d39a0c0305e82c3301", null)]
    [InlineData("Synthetic long identity provider 3f2504e04f8911d39a0c0305e82c3301", " ")]
    [InlineData("Anything at all", "test")]
    [InlineData("Anything at all", " TEST ")]
    public void Machine_made_and_test_kind_entries_are_recognized(string name, string? kind) =>
        Assert.True(ProviderNameMatcher.IsTestEntry(name, kind));

    [Theory]
    [InlineData("Aultman OneChart", null)]
    [InlineData("Axess Pointe Community Health Inc.", "Community health center")]
    [InlineData("Epic Systems Clinic", null)]
    [InlineData("Synthetic Health Partners", null)]
    [InlineData("Epic-1a2b3c4d", "Health system (Epic)")]
    [InlineData("Provider-6d040a4bfbc", null)]
    [InlineData("CcdaProv Health", null)]
    public void A_real_provider_is_never_taken_for_a_test_entry(string name, string? kind) =>
        Assert.False(ProviderNameMatcher.IsTestEntry(name, kind));
}
