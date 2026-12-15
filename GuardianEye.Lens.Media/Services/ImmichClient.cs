using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GuardianEye.Core.Tools;

namespace GuardianEye.Lens.Media.Services;

public sealed class ImmichClient(HttpClient http, ImmichSettings settings)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<JsonDocument> SearchAsync(
        string login,
        string query,
        string? type,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int limit,
        CancellationToken cancellationToken = default
    )
    {
        var credential = CredentialFor(login);
        using var request = CreateRequest(HttpMethod.Post, "api/search/smart", credential.ApiKey);
        request.Content = JsonContent.Create(
            new
            {
                query,
                page = 1,
                size = Math.Clamp(limit, 1, 30),
                searchFilter = new
                {
                    type = type?.ToUpperInvariant(),
                    takenAfter = from,
                    takenBefore = to,
                    withExif = false,
                    withPeople = false,
                },
            },
            options: Json
        );

        using var response = await http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken
        );
        await EnsureSuccess(response);
        return await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken
        );
    }

    public Uri ViewerLink(string login, string assetId)
    {
        _ = CredentialFor(login);
        if (!Guid.TryParse(assetId, out _))
            throw new ArgumentException("assetId must be an Immich asset id.", nameof(assetId));
        return new Uri(settings.BaseUrl, $"photos/{Uri.EscapeDataString(assetId)}");
    }

    private ImmichUserCredential CredentialFor(string login) =>
        settings.Users.FirstOrDefault(user =>
            string.Equals(user.Login, login, StringComparison.Ordinal)
        )
        ?? throw new UnauthorizedAccessException(
            "This GuardianEye login has no Immich account configured."
        );

    private HttpRequestMessage CreateRequest(HttpMethod method, string path, string apiKey)
    {
        var request = new HttpRequestMessage(method, new Uri(settings.BaseUrl, path));
        request.Headers.Add("x-api-key", apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private static Task EnsureSuccess(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
            return Task.CompletedTask;
        // Do not echo Immich response bodies; they can contain paths or other private metadata.
        var status = (int)response.StatusCode;
        throw new ToolException(
            status switch
            {
                401 or 403 => "Immich rejected this user's API key or its permissions.",
                404 =>
                    "The configured Immich API endpoint was not found. Check the server URL and Immich version.",
                _ => $"Immich search failed with HTTP {status}.",
            }
        );
    }
}
