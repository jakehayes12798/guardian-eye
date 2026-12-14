using System.Text.Json;
using GuardianEye.Lens.Health.Services;
using Xunit;

namespace GuardianEye.Tests;

public class SmartFhirListTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string EpicList(string code, string status, string? ref1 = null) =>
        "{\"resourceType\":\"List\",\"id\":\"l-"
        + code
        + status
        + "\",\"status\":\""
        + status
        + "\",\"code\":{\"coding\":[{\"system\":\"http://open.epic.com/FHIR/StructureDefinition/list-type\",\"code\":\""
        + code
        + "\"}]}"
        + (ref1 is null ? "" : ",\"entry\":[{\"item\":{\"reference\":\"" + ref1 + "\"}}]")
        + "}";

    private static readonly DateTimeOffset Now = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Current_problem_and_allergy_lists_get_a_section_code_and_a_date_and_retired_lists_are_dropped()
    {
        var input = new List<JsonElement>
        {
            J(EpicList("problems", "current", "Condition/c1")),
            J(EpicList("allergies", "current")),
            J(EpicList("medications", "retired", "MedicationRequest/m1")),
        };
        var output = SmartFhirSync
            .WithCurrentLists(input, [], Now)
            .Where(r => r.GetProperty("id").GetString() != "epic-current-medications")
            .ToList();
        Assert.Equal(2, output.Count);
        var problems = output.Single(r =>
            r.GetProperty("code").GetProperty("coding")[0].GetProperty("code").GetString()
            == "11450-4"
        );
        Assert.Equal("2026-12-07T10:00:00Z", problems.GetProperty("date").GetString());
        Assert.Equal(
            "Condition/c1",
            problems
                .GetProperty("entry")[0]
                .GetProperty("item")
                .GetProperty("reference")
                .GetString()
        );
    }

    [Fact]
    public void A_current_medication_list_is_built_from_active_orders_only()
    {
        var input = new List<JsonElement>
        {
            J("{\"resourceType\":\"MedicationRequest\",\"id\":\"m1\",\"status\":\"active\"}"),
            J("{\"resourceType\":\"MedicationRequest\",\"id\":\"m2\",\"status\":\"stopped\"}"),
        };
        var list = SmartFhirSync
            .WithCurrentLists(input, [], Now)
            .Single(r => r.GetProperty("id").GetString() == "epic-current-medications");
        Assert.Equal(
            "10160-0",
            list.GetProperty("code").GetProperty("coding")[0].GetProperty("code").GetString()
        );
        var refs = list.GetProperty("entry")
            .EnumerateArray()
            .Select(e => e.GetProperty("item").GetProperty("reference").GetString())
            .ToList();
        Assert.Equal(["MedicationRequest/m1"], refs);
    }

    [Fact]
    public void No_medication_list_is_built_when_the_medication_search_failed()
    {
        var output = SmartFhirSync.WithCurrentLists(
            [],
            [
                "MedicationRequest: HTTP 403",
                "Condition?category=problem-list-item: HTTP 403",
                "AllergyIntolerance: HTTP 403",
            ],
            Now
        );
        Assert.Empty(output);
    }

    private static JsonElement Cond(string id, string category, string? clinical) =>
        J(
            "{\"resourceType\":\"Condition\",\"id\":\""
                + id
                + "\",\"category\":[{\"coding\":[{\"code\":\""
                + category
                + "\"}]}]"
                + (
                    clinical is null
                        ? ""
                        : ",\"clinicalStatus\":{\"coding\":[{\"code\":\"" + clinical + "\"}]}"
                )
                + "}"
        );

    private static List<string?> Refs(JsonElement list) =>
        list.TryGetProperty("entry", out var e)
            ? e.EnumerateArray()
                .Select(x => x.GetProperty("item").GetProperty("reference").GetString())
                .ToList()
            : [];

    [Fact]
    public void Without_epic_lists_the_problem_list_is_built_from_active_problem_list_conditions_only()
    {
        var input = new List<JsonElement>
        {
            Cond("c1", "problem-list-item", "active"),
            Cond("c2", "problem-list-item", "resolved"),
            Cond("c3", "encounter-diagnosis", "active"),
            Cond("c4", "problem-list-item", null),
        };
        var list = SmartFhirSync
            .WithCurrentLists(input, ["List?code=problems: HTTP 403"], Now)
            .Single(r => r.GetProperty("id").GetString() == "epic-current-problems");
        Assert.Equal(["Condition/c1", "Condition/c4"], Refs(list));
        Assert.Equal("2026-12-07T10:00:00Z", list.GetProperty("date").GetString());
    }

    [Fact]
    public void Without_epic_lists_the_allergy_list_is_built_from_allergies_that_are_not_inactive_or_in_error()
    {
        var input = new List<JsonElement>
        {
            J(
                "{\"resourceType\":\"AllergyIntolerance\",\"id\":\"a1\",\"clinicalStatus\":{\"coding\":[{\"code\":\"active\"}]}}"
            ),
            J(
                "{\"resourceType\":\"AllergyIntolerance\",\"id\":\"a2\",\"clinicalStatus\":{\"coding\":[{\"code\":\"inactive\"}]}}"
            ),
            J(
                "{\"resourceType\":\"AllergyIntolerance\",\"id\":\"a3\",\"verificationStatus\":{\"coding\":[{\"code\":\"entered-in-error\"}]}}"
            ),
        };
        var list = SmartFhirSync
            .WithCurrentLists(input, [], Now)
            .Single(r => r.GetProperty("id").GetString() == "epic-current-allergies");
        Assert.Equal(["AllergyIntolerance/a1"], Refs(list));
    }

    [Fact]
    public void An_epic_list_is_kept_and_no_second_list_is_built_over_it()
    {
        var input = new List<JsonElement>
        {
            J(EpicList("problems", "current", "Condition/c1")),
            Cond("c9", "problem-list-item", "active"),
        };
        var lists = SmartFhirSync
            .WithCurrentLists(input, [], Now)
            .Where(r =>
                r.GetProperty("resourceType").GetString() == "List"
                && r.GetProperty("code").GetRawText().Contains("11450-4")
            )
            .ToList();
        Assert.Single(lists);
        Assert.Equal(["Condition/c1"], Refs(lists[0]));
    }

    [Fact]
    public void A_failed_condition_search_builds_no_problem_list()
    {
        var output = SmartFhirSync.WithCurrentLists(
            [],
            ["Condition?category=problem-list-item: HTTP 500"],
            Now
        );
        Assert.DoesNotContain(output, r =>
            r.GetProperty("id").GetString() == "epic-current-problems"
        );
    }
}
