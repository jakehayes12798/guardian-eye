using System.Security.Claims;
using System.Text.Json;
using GuardianEye.Core.Auditing;
using GuardianEye.Core.Tools;
using GuardianEye.Lens.Health.Services;
using Microsoft.AspNetCore.Http.Features;

namespace GuardianEye.Gateway;

internal static class HealthConnectEndpoint
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        MaxDepth = 12,
    };

    internal static async Task<IResult> ImportAsync(
        HttpContext http,
        HealthConnectImporter importer
    )
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!http.Request.IsHttps)
            return Error(
                400,
                "The Health Connect upload requires HTTPS. Check the gateway URL and reconnect before retrying."
            );
        if (http.Features.Get<MobileSession>() is not { } session)
            return Error(
                401,
                "The Health Connect upload requires an active native session. Sign in again on the phone and retry."
            );
        if (GatewayPolicy.AccessOf(http.User) != "write")
            return Error(
                403,
                "This account or token has read-only gateway access. Ask the household administrator to enable write access, then sign in again."
            );
        if (!http.Request.HasJsonContentType())
            return Error(
                415,
                "Health Connect requires a JSON request body. Send the summaries with Content-Type application/json and retry."
            );
        if (http.Request.ContentLength > HealthConnectImporter.MaximumBytes)
            return TooLarge();
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } maxSize)
            maxSize.MaxRequestBodySize = HealthConnectImporter.MaximumBytes;
        try
        {
            var batch = await JsonSerializer.DeserializeAsync<HealthConnectBatch>(
                http.Request.Body,
                Json,
                http.RequestAborted
            );
            if (batch is null)
                return Error(
                    400,
                    "The Health Connect request body is null. Send a JSON batch containing summarized observations."
                );
            using var audit = AuditContext.Begin(
                $"{http.User.FindFirstValue("iss")}|{http.User.FindFirstValue("sub")}",
                "remote",
                http.TraceIdentifier
            );
            var result = await importer.ImportAsync(session.PersonId, batch, http.RequestAborted);
            return Results.Ok(
                new
                {
                    result.IngestRunId,
                    result.Added,
                    result.Updated,
                    result.Skipped,
                    rejected = 0,
                }
            );
        }
        catch (JsonException)
        {
            return Error(
                400,
                "The Health Connect payload is malformed or contains an unknown field. Check the batch schema and send only supported summary fields."
            );
        }
        catch (BadHttpRequestException e)
            when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return TooLarge();
        }
        catch (UnauthorizedAccessException e)
        {
            return Error(403, e.Message);
        }
        catch (ToolException e)
        {
            return Error(400, e.Message);
        }
    }

    internal static IResult Error(int status, string message) =>
        Results.Json(new { error = message }, statusCode: status);

    private static IResult TooLarge() =>
        Error(
            413,
            $"The Health Connect request exceeds the {HealthConnectImporter.MaximumBytes}-byte body limit. Split the batch into smaller requests and retry."
        );
}
