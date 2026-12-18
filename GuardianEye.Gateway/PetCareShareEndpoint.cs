using System.Text.Json;
using GuardianEye.Core.Auditing;
using GuardianEye.Lens.Pets.Services;

namespace GuardianEye.Gateway;

internal static class PetCareShareEndpoint
{
    internal const string Limit = "pet-care-share";
    internal const int MaxRequestBytes = 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static IResult Landing(HttpContext http, string nonce)
    {
        SetPrivacyHeaders(http);
        return http.Request.IsHttps
            ? Results.Content(
                Page.Replace("SCRIPT_NONCE", nonce, StringComparison.Ordinal),
                "text/html; charset=utf-8"
            )
            : Unavailable();
    }

    internal static async Task<IResult> ReadAsync(HttpContext http, PetCareShares shares)
    {
        SetPrivacyHeaders(http);
        if (!http.Request.IsHttps)
            return Unavailable();
        using var audit = AuditContext.Begin("pet-care-recipient", "remote", http.TraceIdentifier);
        string? credential = null;
        if (
            http.Request.HasJsonContentType() && http.Request.ContentLength is not > MaxRequestBytes
        )
        {
            try
            {
                using var json = await JsonDocument.ParseAsync(
                    http.Request.Body,
                    cancellationToken: http.RequestAborted
                );
                if (
                    json.RootElement.ValueKind == JsonValueKind.Object
                    && json.RootElement.TryGetProperty("credential", out var value)
                    && value.ValueKind == JsonValueKind.String
                )
                    credential = value.GetString();
            }
            catch (JsonException) { }
            catch (BadHttpRequestException e)
                when (e.StatusCode == StatusCodes.Status413PayloadTooLarge) { }
        }
        var summary = await shares.ReadAsync(credential, http.RequestAborted);
        return summary is null ? Unavailable() : Results.Json(summary, Json);
    }

    private static IResult Unavailable() =>
        Results.Json(
            new { error = "This pet care link is unavailable. Ask the pet owner for a new link." },
            statusCode: 404
        );

    private static void SetPrivacyHeaders(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        http.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
    }

    private const string Page = """
        <!doctype html>
        <html lang="en">
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Pet care summary</title>
        <style>
          body { font: 1rem/1.55 system-ui, sans-serif; margin: 2rem auto; max-width: 42rem; padding: 0 1rem; color: #202a24; }
          article { border-top: 1px solid #b9c8bc; margin-top: 1.5rem; }
          h2 { margin-bottom: .25rem; }
        </style>
        <main>
          <h1>Pet care summary</h1>
          <p id="message" role="status">Opening the share…</p>
          <div id="pets"></div>
          <noscript>Enable JavaScript to open the private care link.</noscript>
        </main>
        <script nonce="SCRIPT_NONCE">
          const credential = location.hash.slice(1);
          history.replaceState(null, "", location.pathname);
          const status = document.getElementById("message");
          const unavailable = "This pet care link is unavailable. Ask the pet owner for a new link.";
          const element = (tag, text) => {
            const node = document.createElement(tag);
            node.textContent = text;
            return node;
          };
          function list(container, title, rows) {
            container.append(element("h3", title));
            if (!rows.length) {
              container.append(element("p", "None recorded."));
              return;
            }
            const items = document.createElement("ul");
            for (const row of rows) items.append(element("li", row));
            container.append(items);
          }
          async function openShare() {
            if (!credential) { status.textContent = unavailable; return; }
            try {
              const response = await fetch("/pet-care/read", {
                method: "POST", credentials: "omit", cache: "no-store",
                headers: {"Content-Type": "application/json"},
                body: JSON.stringify({credential})
              });
              if (!response.ok) {
                status.textContent = response.status === 429 ? "Too many requests. Wait a minute and reopen the original link." : unavailable;
                return;
              }
              const data = await response.json();
              status.textContent = "Available until " + new Date(data.expiresAt).toLocaleString();
              for (const pet of data.pets) {
                const article = document.createElement("article");
                article.append(element("h2", pet.name));
                list(article, "Vaccinations", pet.vaccinations.map(v => [
                  v.vaccine, "Given " + v.administeredOn, v.nextDueOn && "Next due " + v.nextDueOn
                ].filter(Boolean).join(" · ")));
                list(article, "Current medications", pet.medications.map(m => [
                  m.name, m.dose, m.route, m.frequency, m.nextDueOn && "Review " + m.nextDueOn
                ].filter(Boolean).join(" · ")));
                document.getElementById("pets").append(article);
              }
            } catch { status.textContent = "Could not reach the gateway. Check your connection and reopen the original link."; }
          }
          openShare();
        </script>
        </html>
        """;
}
