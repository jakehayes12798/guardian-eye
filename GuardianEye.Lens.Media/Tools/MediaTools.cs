using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using GuardianEye.Core.Auditing;
using GuardianEye.Core.Tools;
using GuardianEye.Lens.Media.Services;
using ModelContextProtocol.Server;

namespace GuardianEye.Lens.Media.Tools;

[McpServerToolType]
public sealed class MediaTools(ImmichClient immich)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [
        McpServerTool(Name = "search_media", ReadOnly = true),
        Description(
            "Search the signed-in user's Immich library for photos and videos using natural-language visual search. Optional type is IMAGE or VIDEO. Dates use ISO-8601. Returns compact metadata only; it never returns image or video bytes. Use get_media_link to open a result in Immich."
        )
    ]
    public Task<string> SearchMedia(
        string query,
        [Description("IMAGE or VIDEO")] string? type = null,
        [Description("ISO-8601 inclusive start date/time")] string? from = null,
        [Description("ISO-8601 inclusive end date/time")] string? to = null,
        int limit = 10,
        CancellationToken cancellationToken = default
    ) => ToolErrors.RunAsync("search_media", async () =>
        {
            if (string.IsNullOrWhiteSpace(query))
                throw new ArgumentException("query must not be empty.", nameof(query));
            if (
                type is not null
                && !new[] { "IMAGE", "VIDEO" }.Contains(type.Trim().ToUpperInvariant())
            )
                throw new ArgumentException("type must be IMAGE or VIDEO.", nameof(type));
            var start = ParseDate(from, nameof(from));
            var end = ParseDate(to, nameof(to));
            if (start is not null && end is not null && start > end)
                throw new ArgumentException("from must be earlier than or equal to to.");

            using var result = await immich.SearchAsync(
                AuditContext.Current.Actor,
                query.Trim(),
                type?.Trim().ToUpperInvariant(),
                start,
                end,
                limit,
                cancellationToken
            );
            var assets = FindAssets(result.RootElement);
            var rows = assets
                .EnumerateArray()
                .Take(Math.Clamp(limit, 1, 30))
                .Select(asset => new
                {
                    id = String(asset, "id"),
                    fileName = String(asset, "originalFileName"),
                    type = String(asset, "type"),
                    takenAt = String(asset, "fileCreatedAt") ?? String(asset, "localDateTime"),
                    isFavorite = Bool(asset, "isFavorite"),
                })
                .ToArray();
            return JsonSerializer.Serialize(new { count = rows.Length, results = rows }, Json);
        });

    [
        McpServerTool(Name = "get_media_link", ReadOnly = true),
        Description(
            "Returns the signed-in user's authenticated Immich viewer URL for an asset id returned by search_media. The user must be signed into Immich to view it. No media bytes or public share links are created."
        )
    ]
    public Task<string> GetMediaLink(string id) => ToolErrors.RunAsync("get_media_link", () =>
        {
            var url = immich.ViewerLink(AuditContext.Current.Actor, id);
            return Task.FromResult(JsonSerializer.Serialize(new { url = url.ToString() }, Json));
        });

    private static DateTimeOffset? ParseDate(string? value, string parameter)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (
            DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out var date
            )
        )
            return date;
        throw new ArgumentException(
            $"{parameter} must be an ISO-8601 date or timestamp.",
            parameter
        );
    }

    private static JsonElement FindAssets(JsonElement root)
    {
        if (
            root.TryGetProperty("assets", out var assets)
            && assets.TryGetProperty("items", out var items)
            && items.ValueKind == JsonValueKind.Array
        )
            return items;
        throw new ToolException(
            "Immich returned an unexpected search response. Check the configured Immich version."
        );
    }

    private static string? String(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool? Bool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value)
        && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;
}
