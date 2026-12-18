using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GuardianEye.Core.Tools;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;

namespace GuardianEye.Lens.Health.Services;

/// <summary>A versioned Android Health Connect summary upload.</summary>
/// <param name="SourceSystem">The source system, health_connect.</param>
/// <param name="CollectorVersion">The app collector's version.</param>
/// <param name="BatchId">A stable ID reused on retry.</param>
/// <param name="SubjectId">The ward's person ID, or null for the caller.</param>
/// <param name="Items">Summaries the person enabled on their device.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HealthConnectBatch(
    string? SourceSystem,
    string? CollectorVersion,
    Guid BatchId,
    Guid? SubjectId,
    HealthConnectItem?[]? Items
);

/// <summary>One daily total, sleep session, heart-rate summary, or workout session.</summary>
/// <param name="Kind">Steps, sleep, heart_rate, or workout.</param>
/// <param name="SourceKey">A stable source-specific key for the day or session.</param>
/// <param name="DataOrigin">The source Android package.</param>
/// <param name="Start">The start timestamp with source offset.</param>
/// <param name="End">The end timestamp with source offset.</param>
/// <param name="Total">Step count for steps, or duration for sleep and workouts.</param>
/// <param name="Minimum">Optional daily minimum heart rate.</param>
/// <param name="Mean">Optional daily mean heart rate.</param>
/// <param name="Maximum">Optional daily maximum heart rate.</param>
/// <param name="Resting">Optional resting heart rate.</param>
/// <param name="Distance">Optional workout distance.</param>
/// <param name="Energy">Optional workout energy.</param>
/// <param name="Activity">The source workout activity coding.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HealthConnectItem(
    string? Kind,
    string? SourceKey,
    string? DataOrigin,
    string? Start,
    string? End,
    HealthConnectQuantity? Total,
    HealthConnectQuantity? Minimum,
    HealthConnectQuantity? Mean,
    HealthConnectQuantity? Maximum,
    HealthConnectQuantity? Resting,
    HealthConnectQuantity? Distance,
    HealthConnectQuantity? Energy,
    HealthConnectActivity? Activity
);

/// <summary>A measurement expressed in the original units.</summary>
/// <param name="Value">The nonnegative source value.</param>
/// <param name="Unit">The source unit token.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HealthConnectQuantity(decimal? Value, string? Unit);

/// <summary>The activity coding supplied by the workout source.</summary>
/// <param name="System">The source coding system URI.</param>
/// <param name="Code">The source activity code.</param>
/// <param name="Display">The optional source activity display.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HealthConnectActivity(string? System, string? Code, string? Display);

internal static class HealthConnectMapping
{
    internal const string System = "urn:guardian-eye:health-connect";
    internal const string Mapper = "health-connect-summary-1";

    private static readonly Dictionary<string, string> Steps = new() { ["steps"] = "{steps}" };
    private static readonly Dictionary<string, string> Duration = new()
    {
        ["s"] = "s",
        ["min"] = "min",
        ["h"] = "h",
    };
    private static readonly Dictionary<string, string> Rate = new() { ["bpm"] = "{beats}/min" };
    private static readonly Dictionary<string, string> Distance = new()
    {
        ["m"] = "m",
        ["km"] = "km",
    };
    private static readonly Dictionary<string, string> Energy = new()
    {
        ["kcal"] = "kcal",
        ["kJ"] = "kJ",
    };

    internal sealed record Mapped(
        string Id,
        string Kind,
        string Display,
        string Raw,
        DateTimeOffset Start,
        DateTimeOffset End,
        string SourceKey,
        string ContentHash
    );

    internal static Mapped Map(HealthConnectItem? item, int index, Guid subject)
    {
        if (item is null)
            throw Invalid(index, "the item is null");
        if (item.Kind is not ("steps" or "sleep" or "heart_rate" or "workout"))
            throw Invalid(index, "kind must be steps, sleep, heart_rate, or workout");
        if (
            !ValidText(item.SourceKey, 200)
            || !ValidText(item.DataOrigin, 200)
            || !item.DataOrigin!.Contains('.')
            || item.DataOrigin.Split('.')
                .Any(segment =>
                    segment.Length == 0
                    || !segment.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
                )
        )
            throw Invalid(
                index,
                "sourceKey must be 1–200 characters and dataOrigin must be a source app package"
            );
        if (
            !Timestamp(item.Start, out var start)
            || !Timestamp(item.End, out var end)
            || end <= start
        )
            throw Invalid(
                index,
                "start and end must be ordered ISO 8601 timestamps with explicit offsets"
            );

        var rateItems = new (string Code, HealthConnectQuantity? Measurement)[]
        {
            ("minimum", item.Minimum),
            ("mean", item.Mean),
            ("maximum", item.Maximum),
            ("resting", item.Resting),
        };
        var hasRate = rateItems.Any(r => r.Measurement is not null);
        if (
            hasRate != (item.Kind == "heart_rate")
            || (item.Total is null) != (item.Kind == "heart_rate")
        )
            throw Invalid(
                index,
                "heart_rate requires at least one rate and other kinds require a total"
            );
        if (
            item.Kind != "workout"
            && (item.Distance is not null || item.Energy is not null || item.Activity is not null)
        )
            throw Invalid(index, "only workouts may include activity, distance, or energy");
        if (
            item.Kind == "workout"
            && (
                item.Activity is not { } activity
                || !ValidText(activity.System, 200)
                || !Uri.TryCreate(activity.System, UriKind.Absolute, out _)
                || !ValidText(activity.Code, 100)
                || (activity.Display is not null && !ValidText(activity.Display, 200))
            )
        )
            throw Invalid(
                index,
                "a workout requires an activity system URI and code, with an optional display"
            );

        var display = item.Kind switch
        {
            "steps" => "Daily steps",
            "sleep" => "Sleep duration",
            "heart_rate" => "Daily heart rate",
            _ => "Workout summary",
        };
        var keyHash = Hash(
            JsonSerializer.Serialize(new[] { item.Kind, item.DataOrigin, item.SourceKey })
        );
        var observation = new Observation
        {
            Id = "hc-" + keyHash[..48],
            Status = ObservationStatus.Final,
            Code = new CodeableConcept(System, item.Kind, display, display),
            Subject = new ResourceReference("Patient/" + subject.ToString("N")),
            Effective = new Period { Start = item.Start, End = item.End },
            Identifier =
            [
                new Identifier(System + ":source-key", item.SourceKey),
                new Identifier(System + ":data-origin", item.DataOrigin),
            ],
        };
        if (item.Kind is "steps" or "sleep")
            observation.Value = Quantity(
                item.Total!,
                item.Kind == "steps" ? Steps : Duration,
                "total",
                index
            );
        if (item.Kind == "heart_rate")
            foreach (var rate in rateItems.Where(r => r.Measurement is not null))
                AddComponent(
                    observation,
                    rate.Code,
                    Quantity(rate.Measurement!, Rate, rate.Code, index)
                );
        if (item.Kind == "workout")
        {
            AddComponent(observation, "duration", Quantity(item.Total!, Duration, "total", index));
            if (item.Distance is not null)
                AddComponent(
                    observation,
                    "distance",
                    Quantity(item.Distance, Distance, "distance", index)
                );
            if (item.Energy is not null)
                AddComponent(observation, "energy", Quantity(item.Energy, Energy, "energy", index));
            AddComponent(
                observation,
                "activity",
                new CodeableConcept(
                    item.Activity!.System,
                    item.Activity.Code,
                    item.Activity.Display
                )
            );
        }
        if (item.Kind == "steps" && item.Total!.Value % 1 != 0)
            throw Invalid(index, "a step total must be a whole number");

        var raw = Compact(FhirJsonSerializer.Default.SerializeToString(observation));
        // Source keys may change after a phone restore, even when the summary is identical.
        var content = item with { SourceKey = null };
        return new Mapped(
            observation.Id!,
            item.Kind,
            display,
            raw,
            start,
            end,
            item.SourceKey!,
            Hash("health_connect:" + JsonSerializer.Serialize(content))
        );
    }

    private static void AddComponent(Observation observation, string code, DataType value) =>
        observation.Component.Add(
            new Observation.ComponentComponent
            {
                Code = new CodeableConcept(System, code, text: code),
                Value = value,
            }
        );

    private static Quantity Quantity(
        HealthConnectQuantity measurement,
        Dictionary<string, string> units,
        string field,
        int index
    )
    {
        if (
            measurement.Value is not >= 0
            || measurement.Unit is not { } unit
            || !units.TryGetValue(unit, out var code)
        )
            throw Invalid(
                index,
                $"{field} must contain a nonnegative value and a unit from {string.Join(", ", units.Keys)}"
            );
        return new Quantity
        {
            Value = measurement.Value,
            Unit = unit,
            System = "http://unitsofmeasure.org",
            Code = code,
        };
    }

    internal static bool ValidText(string? value, int maximum) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maximum
        && value == value.Trim()
        && !value.Any(char.IsControl);

    private static bool Timestamp(string? value, out DateTimeOffset timestamp)
    {
        timestamp = default;
        return value is { Length: >= 20 and <= 35 }
            && value[10] == 'T'
            && (value.EndsWith('Z') || value[^6] is '+' or '-')
            && DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out timestamp
            );
    }

    internal static string Compact(string raw)
    {
        using var document = JsonDocument.Parse(raw);
        return JsonSerializer.Serialize(document.RootElement);
    }

    internal static string Hash(string raw) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    private static ToolException Invalid(int index, string reason) =>
        new(
            $"Health Connect item {index + 1} could not be imported because {reason}. Correct the summary and resend the batch."
        );
}
