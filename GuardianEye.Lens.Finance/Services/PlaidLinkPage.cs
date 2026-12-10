using System.Text.Json;

namespace GuardianEye.Lens.Finance.Services;

/// <summary>The gateway-hosted page that opens Plaid Link. Plain HTML and Plaid's own script: no framework, and no token other than the one-use link token.</summary>
public static class PlaidLinkPage
{
    /// <summary>Renders the page for one pending link. The link token and state are emitted as JSON string literals, which escape HTML-sensitive characters. The response nonce authorizes the two required scripts under the gateway CSP.</summary>
    public static string Render(string state, string linkToken, string nonce)
    {
        var s = JsonSerializer.Serialize(state);
        var t = JsonSerializer.Serialize(linkToken);
        return $$"""
            <!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>GuardianEye</title>
            <p id="msg" style="font-family:sans-serif;font-size:1.1rem;margin:2rem">Opening your bank sign-in...</p>
            <script nonce="{{nonce}}" src="https://cdn.plaid.com/link/v2/stable/link-initialize.js"></script>
            <script nonce="{{nonce}}">
            const state = {{s}};
            const show = text => { document.getElementById('msg').textContent = text; };
            const handler = Plaid.create({
              token: {{t}},
              onSuccess: async (publicToken, metadata) => {
                show('Finishing...');
                try {
                  const r = await fetch('/plaid/callback', { method: 'POST', headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ state, publicToken, institutionName: metadata && metadata.institution ? metadata.institution.name : null }) });
                  show((await r.json()).message);
                } catch { show('Linking did not finish. Ask your assistant to check the connection.'); }
              },
              onExit: () => show('Sign-in closed. Ask your assistant for a new link to try again.'),
            });
            handler.open();
            </script>
            """;
    }
}
