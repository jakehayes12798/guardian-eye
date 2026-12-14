# GuardianEye.Gateway

Draft. The authenticated HTTP entry point for the Lenses. Today it hosts the Pets Lens tools in the same process, so the gateway and the node's authorization are one process boundary; they can be split later (ADR-0011, ADR-0012).

## What it does

- Serves MCP over Streamable HTTP (stateless) at `/mcp`, bound to loopback only. Remote access is meant to arrive through Tailscale Funnel pointing at this port, never by binding a public address.
- Requires a bearer token on every `/mcp` request. An unauthenticated request gets `401` with an RFC 9728 `WWW-Authenticate` header pointing at `/.well-known/oauth-protected-resource/mcp`, so MCP clients can discover how to sign in.
- Validates the token (signature, issuer, audience, expiry) against the configured OIDC issuer.
- Maps the caller to a household member by issuer-qualified subject (`{iss}|{sub}`), never by email. A valid token for someone not on the list gets `403`.
- Applies a per-tool allow-list by access level. Anything not listed is denied.

| Access | Tools |
|---|---|
| read | list_pets, get_pet_record, get_measurement_history, get_upcoming_due, list_documents |
| write | the read tools plus add_pet, update_pet, record_visit, record_vaccination, record_medication, record_condition, record_measurement |
| never remote | import_document (reads files from the host PC's Pending folder), update_visit/vaccination/medication/condition/measurement, delete_record (corrections stay local; every write is logged in pets.change_log with actor, origin and request id) |

- Serves one more anonymous route besides the brand assets and `/healthz`: `/health-systems/callback`, the patient portal OAuth callback. It finishes a sign-in started by `start_health_connection` (a write-level tool) only for a one-time, unexpired `state` the server issued, and otherwise hands the browser on to the local `--health-connect` listener. It is rate limited. See [ADR-0019](../adr/0019-connect-epic-records-from-chat.md).
- Hides tools the caller can't use from `tools/list`, and writes an audit line (tool, issuer-qualified subject, error flag) for every call and every denial. Arguments and results are not logged.
- Fails closed at startup, and again after Kestrel binds: every listen address (not just the first) must be plain-HTTP loopback, `Gateway:PublicUrl` must be HTTPS outside Development, and the server answers 503 until the bound addresses have been checked. No `Gateway:Authority` (or dev key) means it won't start, an empty user list means it won't start, a non-loopback listen address means it won't start, and `Gateway:DevSigningKey` is refused outside `ASPNETCORE_ENVIRONMENT=Development`.

## Configuration (User Secrets for `GuardianEye.Gateway`)

| Key | Meaning |
|---|---|
| `Gateway:Authority` | OIDC issuer URL, for example the Auth0 tenant |
| `Gateway:Audience` | API identifier tokens must carry (default `guardianeye-mcp`) |
| `Gateway:PublicUrl` | The public HTTPS address (the Funnel URL), used in discovery metadata |
| `Gateway:Users:N:Subject` / `Name` / `Access` | Allow-list entry; Access is `read` or `write` |
| `Gateway:DevSigningKey` | Development only: signs locally minted test tokens |
| `GuardianEye:Database:ConnectionStringSecretId` (environment variable `GuardianEye__Database__ConnectionStringSecretId`) | Bitwarden secret ID used for local Gateway runs; the installed service uses its generated least-privilege database connection from the protected service settings file |

## Testing locally without an identity provider

With a `DevSigningKey` and dev users set, mint a token with `dotnet run --project GuardianEye.Gateway -- --mint-dev-token dev-writer` and send it as `Authorization: Bearer ...`. Verified locally: no token returns 401, an unlisted person returns 403, a reader sees only the read tools and can't call a write tool, a writer can't call `import_document` or an unknown tool, and each call writes an audit line.

## Not done yet

- A real identity provider (Auth0 with Google sign-in is the leading candidate) and verifying a phone client end to end.
- The household user and grant tables from ADR-0007; the allow-list is configuration for now.
- Funnel exposure, which waits until the identity provider works.
- Rate limiting and a database-backed audit log.

## Audit and import changes (from the Codex review)

- Every write (create, update, delete, import) is recorded in `pets.change_log` with the actor (`{iss}|{sub}` remotely, `local` over stdio), origin, request id, and the record before and after. A database trigger makes the table append-only; it rejects UPDATE, DELETE and TRUNCATE.
- `import_document` takes a filename only. It reads from `Pending/` under the document root, rejects paths and links, reads the file once so the hash and the stored copy are the same bytes, and moves the file to `Processed/`. To import, copy the PDF into `C:/Dev/guardianeye-documents/Pending`, then call the tool with its name.

## Running as a service

`scripts/install-gateway-service.ps1` (elevated) installs the gateway as the Windows service `GuardianEyeGateway`: delayed auto-start after PostgreSQL, automatic restart after a crash, running as `NT SERVICE\GuardianEyeGateway`. Its settings live in `C:\ProgramData\GuardianEye\gateway.settings.json` (readable only by SYSTEM, Administrators and the service). It connects as the Postgres role `guardianeye_gateway`, which can read, insert and update, delete only pet aliases, and only append to `pets.change_log`. Re-run the script after changing User Secrets (`-SkipPublish`), gateway code, or after a new migration so the role gets its grants. `-Uninstall` removes only the service.
