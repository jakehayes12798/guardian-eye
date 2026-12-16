using System.Text.Json;
using GuardianEye.Core.Tools;
using GuardianEye.Lens.Pets.Services;
using GuardianEye.Lens.Pets.Tools;
using ModelContextProtocol;

namespace GuardianEye.Tests;

/// <summary>The clinic portal address is checked before it is saved, because the owner will later type a password there. Pure, no database.</summary>
public class ClinicPortalAddressTests
{
    /// <summary>A https address is accepted and put in standard form.</summary>
    [Theory]
    [InlineData(
        "https://portal.example.org/example-clinic",
        "https://portal.example.org/example-clinic"
    )]
    [InlineData(
        "  HTTPS://Portal.Example.ORG/Example-Clinic  ",
        "https://portal.example.org/Example-Clinic"
    )]
    public void A_https_address_is_accepted_and_put_in_standard_form(
        string input,
        string expected
    ) => Assert.Equal(expected, ClinicPortalAddress.Normalize(input));

    /// <summary>An unsafe or incomplete address is rejected with the cause and next step.</summary>
    [Theory]
    [InlineData(null, "empty")]
    [InlineData("   ", "empty")]
    [InlineData("portal.example.org/clinic", "not a complete web address")]
    [InlineData("http://portal.example.org/clinic", "only https")]
    [InlineData("ftp://portal.example.org/clinic", "only https")]
    [InlineData("https://owner:secret@portal.example.org/clinic", "user name or password")]
    [InlineData("https://portal.example.org/clinic?token=abc", "query string or fragment")]
    [InlineData("https://portal.example.org/clinic#login", "query string or fragment")]
    [InlineData("https://localhost/clinic", "not a public website name")]
    [InlineData("https://192.168.1.10/clinic", "not a public website name")]
    [InlineData("https://portal/clinic", "not a public website name")]
    public void An_unsafe_or_incomplete_address_is_rejected_with_the_cause_and_next_step(
        string? input,
        string expectedCause
    )
    {
        var error = Assert.Throws<ToolException>(() => ClinicPortalAddress.Normalize(input));

        Assert.Contains(expectedCause, error.Message);
        Assert.Contains("Next step", error.Message);
        Assert.DoesNotContain("secret", error.Message);
    }

    /// <summary>A name that is blank or has no letters or digits is rejected.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("!!! ---")]
    public void A_name_that_is_blank_or_has_no_letters_or_digits_is_rejected(string? input)
    {
        var error = Assert.Throws<ToolException>(() => ClinicPortalAddress.NormalizeName(input));

        Assert.Contains("empty or has no letters or digits", error.Message);
        Assert.Contains("Next step", error.Message);
    }

    /// <summary>A name at the storage limit is accepted and one over is rejected.</summary>
    [Fact]
    public void A_name_at_the_storage_limit_is_accepted_and_one_over_is_rejected()
    {
        var atLimit = new string('n', ClinicPortalAddress.MaxNameLength);

        Assert.Equal(atLimit, ClinicPortalAddress.NormalizeName("  " + atLimit + "  "));
        var error = Assert.Throws<ToolException>(() =>
            ClinicPortalAddress.NormalizeName(atLimit + "n")
        );
        Assert.Contains("limit is 200", error.Message);
        Assert.Contains("Next step", error.Message);
    }

    /// <summary>A malformed address with credentials is refused without echoing them.</summary>
    [Fact]
    public void A_malformed_address_with_credentials_is_refused_without_echoing_them()
    {
        var error = Assert.Throws<ToolException>(() =>
            ClinicPortalAddress.Normalize("https://zqname:zqpass@/")
        );

        Assert.Contains("not a complete web address", error.Message);
        Assert.Contains("Next step", error.Message);
        Assert.DoesNotContain("zqname", error.Message);
        Assert.DoesNotContain("zqpass", error.Message);
    }

    /// <summary>An address that grows past the limit once encoded is rejected before it is stored.</summary>
    [Fact]
    public void An_address_that_grows_past_the_limit_once_encoded_is_rejected_before_it_is_stored()
    {
        var error = Assert.Throws<ToolException>(() =>
            ClinicPortalAddress.Normalize("https://portal.example.org/" + new string('\u732b', 100))
        );

        Assert.Contains("limit is 500", error.Message);
        Assert.Contains("Next step", error.Message);
    }

    /// <summary>A portal kind is trimmed and a blank one means none.</summary>
    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData("  Shepherd  ", "Shepherd")]
    public void A_portal_kind_is_trimmed_and_a_blank_one_means_none(
        string? input,
        string? expected
    ) => Assert.Equal(expected, ClinicPortalAddress.NormalizeKind(input));

    /// <summary>A portal kind at the storage limit is accepted and one over is rejected.</summary>
    [Fact]
    public void A_portal_kind_at_the_storage_limit_is_accepted_and_one_over_is_rejected()
    {
        var atLimit = new string('k', ClinicPortalAddress.MaxKindLength);

        Assert.Equal(atLimit, ClinicPortalAddress.NormalizeKind(atLimit));
        var error = Assert.Throws<ToolException>(() =>
            ClinicPortalAddress.NormalizeKind(atLimit + "k")
        );
        Assert.Contains("limit is 50", error.Message);
        Assert.Contains("Next step", error.Message);
    }

    /// <summary>An address over the length limit is rejected.</summary>
    [Fact]
    public void An_address_over_the_length_limit_is_rejected()
    {
        var error = Assert.Throws<ToolException>(() =>
            ClinicPortalAddress.Normalize("https://portal.example.org/" + new string('a', 600))
        );

        Assert.Contains("limit is 500", error.Message);
    }
}

/// <summary>The clinic tools save, list and change the household's clinics and refuse unsafe addresses. Fixtures are synthetic.</summary>
[Collection("db")]
public class PetClinicToolTests(DbFixture fx)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private (PetsTools Tools, IDisposable Scope) Start() =>
        (fx.Get<PetsTools>(), DbFixture.As("https://test.example/|test|clinic-" + Tag()));

    /// <summary>A clinic is saved and listed with its address.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [DbFact]
    public async Task A_clinic_is_saved_and_listed_with_its_address()
    {
        var (tools, scope) = Start();
        using var _ = scope;
        var name = "Example Veterinary Clinic " + Tag();

        var added = Parse(
            await tools.AddPetClinic(name, "https://portal.example.org/clinic", "Shepherd")
        );
        var listed = Parse(await tools.ListPetClinics());

        Assert.True(added.GetProperty("created").GetBoolean());
        var row = listed.EnumerateArray().Single(c => c.GetProperty("name").GetString() == name);
        Assert.Equal(
            "https://portal.example.org/clinic",
            row.GetProperty("portalAddress").GetString()
        );
        Assert.Equal("Shepherd", row.GetProperty("portalKind").GetString());
        Assert.Equal(added.GetProperty("id").GetGuid(), row.GetProperty("id").GetGuid());
    }

    /// <summary>A name that differs only in case or punctuation reuses the clinic and keeps its address.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [DbFact]
    public async Task A_name_that_differs_only_in_case_or_punctuation_reuses_the_clinic_and_keeps_its_address()
    {
        var (tools, scope) = Start();
        using var _ = scope;
        var tag = Tag();
        var first = Parse(
            await tools.AddPetClinic($"Example Vet {tag}, Inc.", "https://portal.example.org/one")
        );

        var again = Parse(
            await tools.AddPetClinic($"example vet {tag} inc", "https://portal.example.org/two")
        );

        Assert.False(again.GetProperty("created").GetBoolean());
        Assert.Equal(first.GetProperty("id").GetGuid(), again.GetProperty("id").GetGuid());
        Assert.Equal(
            "https://portal.example.org/one",
            again.GetProperty("portalAddress").GetString()
        );
        Assert.Contains("update_pet_clinic", again.GetProperty("note").GetString());
        Assert.Equal(
            1,
            Parse(await tools.ListPetClinics())
                .EnumerateArray()
                .Count(c => c.GetProperty("name").GetString()!.Contains(tag))
        );
    }

    /// <summary>An unsafe address is refused and nothing is saved.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [DbFact]
    public async Task An_unsafe_address_is_refused_and_nothing_is_saved()
    {
        var (tools, scope) = Start();
        using var _ = scope;
        var name = "Example Clinic " + Tag();

        var error = await Assert.ThrowsAsync<McpException>(() =>
            tools.AddPetClinic(name, "http://portal.example.org/clinic")
        );

        Assert.Contains("only https", error.Message);
        Assert.DoesNotContain(Parse(await tools.ListPetClinics()).EnumerateArray(), c =>
            c.GetProperty("name").GetString() == name
        );
    }

    /// <summary>A rejected name saves nothing and leaves an existing clinic unchanged.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [DbFact]
    public async Task A_rejected_name_saves_nothing_and_leaves_an_existing_clinic_unchanged()
    {
        var (tools, scope) = Start();
        using var _ = scope;
        var name = "Example Clinic " + Tag();
        await tools.AddPetClinic(name, "https://portal.example.org/clinic", "Shepherd");

        var added = await Assert.ThrowsAsync<McpException>(() =>
            tools.AddPetClinic("!!!", "https://portal.example.org/other")
        );
        var updated = await Assert.ThrowsAsync<McpException>(() =>
            tools.UpdatePetClinic(name, name: new string('n', 201))
        );

        Assert.Contains("Next step", added.Message);
        Assert.Contains("limit is 200", updated.Message);
        var row = Parse(await tools.ListPetClinics())
            .EnumerateArray()
            .Single(c => c.GetProperty("name").GetString() == name);
        Assert.Equal(
            "https://portal.example.org/clinic",
            row.GetProperty("portalAddress").GetString()
        );
        Assert.Equal("Shepherd", row.GetProperty("portalKind").GetString());
    }

    /// <summary>A clinic is updated by name and its kind can be cleared.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [DbFact]
    public async Task A_clinic_is_updated_by_name_and_its_kind_can_be_cleared()
    {
        var (tools, scope) = Start();
        using var _ = scope;
        var name = "Example Clinic " + Tag();
        await tools.AddPetClinic(name, "https://portal.example.org/old", "Shepherd");

        var updated = Parse(
            await tools.UpdatePetClinic(
                name.ToUpperInvariant(),
                portalAddress: "https://portal.example.org/new",
                portalKind: ""
            )
        );

        Assert.Equal(
            "https://portal.example.org/new",
            updated.GetProperty("portalAddress").GetString()
        );
        Assert.Equal(JsonValueKind.Null, updated.GetProperty("portalKind").ValueKind);
        Assert.Equal(name, updated.GetProperty("name").GetString());
    }

    /// <summary>Renaming onto another clinics name or naming an unknown clinic says what to do.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [DbFact]
    public async Task Renaming_onto_another_clinics_name_or_naming_an_unknown_clinic_says_what_to_do()
    {
        var (tools, scope) = Start();
        using var _ = scope;
        var tag = Tag();
        await tools.AddPetClinic($"Alpha Clinic {tag}", "https://portal.example.org/a");
        await tools.AddPetClinic($"Beta Clinic {tag}", "https://portal.example.org/b");

        var clash = await Assert.ThrowsAsync<McpException>(() =>
            tools.UpdatePetClinic($"Beta Clinic {tag}", name: $"alpha clinic {tag}")
        );
        var unknown = await Assert.ThrowsAsync<McpException>(() =>
            tools.UpdatePetClinic("No Such Clinic " + tag, portalKind: "x")
        );

        Assert.Contains("already named like", clash.Message);
        Assert.Contains("Next step", clash.Message);
        Assert.Contains("Saved clinics:", unknown.Message);
        Assert.Contains($"Alpha Clinic {tag}", unknown.Message);
    }

    /// <summary>Clinic changes are written to the change log without a pet.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [DbFact]
    public async Task Clinic_changes_are_written_to_the_change_log_without_a_pet()
    {
        var (tools, scope) = Start();
        using var _ = scope;
        var id = Parse(
                await tools.AddPetClinic("Example Clinic " + Tag(), "https://portal.example.org/c")
            )
            .GetProperty("id")
            .GetGuid();

        await using var db = fx.Pets();

        Assert.Contains(db.ChangeLog, e =>
            e.Kind == "clinic" && e.RecordId == id && e.Action == "create" && e.PetId == null
        );
    }
}
