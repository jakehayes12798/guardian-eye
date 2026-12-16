# GuardianEye remote (phone) access readiness plan

Status: DRAFT. Prepared 2026-12-04 from local read-only checks and web research. Human review is required before any step is acted on. Nothing described here has been deployed or changed.

## 1. Current state

Tailscale is not installed on the host. A read-only check found no `tailscale` command on PATH, no `C:\Program Files\Tailscale\tailscale.exe`, and no `Tailscale` Windows service. Therefore it is also not signed in, no tailnet exists from this machine, and Funnel has not been enabled. (Checked only for installation; an install in another location or a different Tailscale account on another device cannot be ruled out.)

The Pets Lens (`GuardianEye.Lens.Pets`) is an MCP server over stdio only (`WithStdioServerTransport()` in `Program.cs`, built with `Host.CreateApplicationBuilder`, using the `ModelContextProtocol` 2.4.0 package). It has no HTTP endpoint, no authentication, and no concept of the calling user. It exposes 13 tools: 5 read-only (`list_pets`, `get_pet_record`, `get_measurement_history`, `get_upcoming_due`, `list_documents`) and 8 that write (`add_pet`, `update_pet`, `record_visit`, `record_vaccination`, `record_medication`, `record_condition`, `record_measurement`, `import_document`).

Finding: `import_document` takes a local file path and copies that file into the document store. Exposed remotely, it would let a caller make the host read arbitrary local files. It must never be reachable over a remote transport in its current form.

ADRs 0002, 0003, 0011 and 0012 already require individual OAuth 2.1/OIDC login, node-side authorization, no shared long-lived household token, and no unauthenticated fallback. This plan is consistent with them.

## 2. Tailscale Funnel requirements

Per Tailscale's Funnel documentation, Funnel needs all of the following:

- Tailscale v1.38.3 or later.
- MagicDNS enabled for the tailnet.
- HTTPS certificates enabled for the tailnet (admin console, DNS page). Enabling Funnel from the CLI provisions this.
- A `funnel` node attribute in the tailnet policy file. The CLI adds it; the default targets `autogroup:member`. Only Owners, Admins and Network admins can edit the policy.
- Listening ports are limited to 443, 8443 and 10000, TLS only, on the tailnet's `*.ts.net` name.
- On Windows, serving files needs an Administrator console; port forwarding does not.
- Bandwidth limits exist and cannot be configured. The documentation fetched did not state figures (unconfirmed; verify with Tailscale).
- Funnel is documented as beta. It is public: anyone with the URL can reach it. It provides no user authentication.
- A port cannot serve both Serve and Funnel at once.

Privacy note: enabling HTTPS certificates publishes machine names and the tailnet DNS name to public Certificate Transparency logs. Do not enable it if any machine name is sensitive; rename machines first. Let's Encrypt certificates last 90 days and have rate limits.

## 3. Phone AI clients and remote MCP

Claude (claude.ai, Claude Desktop, Claude mobile)
- Custom connectors are available on Free (one connector), Pro, Max, Ultra, Team and Enterprise. Anthropic's docs state the same authentication infrastructure backs claude.ai, Desktop, mobile, Claude Code and Cowork. They do not explicitly walk through adding a connector on the phone; connectors appear to be added on the web (unconfirmed for mobile add flow; verify by trying).
- Claude connects from Anthropic's cloud, not from the phone. The server must be reachable from the public internet on port 443 (other ports are unsupported). Outbound range is documented as 160.79.104.0/21. This means a tailnet-only (private) endpoint does not work for Claude; Funnel on 443 does.
- Auth options: OAuth 2.0 with DCR or CIMD, your own pre-registered OAuth client, a static header credential (API key or bearer token), or none.
- OAuth specifics: the server must return 401 with a `WWW-Authenticate` header carrying `resource_metadata` (RFC 9728), the authorization server must serve RFC 8414 or OIDC discovery, PKCE S256 is required, the callback is `https://claude.ai/api/mcp/auth_callback`, and Claude uses only the first entry in `authorization_servers`. The authorization server host must also be reachable from Anthropic's range. Entra ID needs the MCP URL registered as an Application ID URI.
- Static bearer: supported on all plans via request headers, but it is a fixed credential. Anthropic's guidance says not to use it to identify the user. On individual plans each person enters their own value, so per-person tokens are technically possible, but this is not the OAuth flow ADR-0012 prefers and would need its own reviewed ADR.
- Transport: Streamable HTTP is the target. A URL ending in `/sse` selects legacy SSE, which Anthropic describes as being phased out (no firm date found).

ChatGPT (checked 2026-12-16)
- **Custom MCP server connections are web-only.** OpenAI's current Help Center explicitly answers the mobile question with 'No - web only.' This applies to ChatGPT's custom MCP connection flow; it does not establish that every first-party app or every ChatGPT capability is unavailable on mobile.
- **Plan eligibility:** custom MCP connections and full MCP support are documented for ChatGPT Business and Enterprise/Edu workspaces on web. Business creation/publication is restricted to admins and owners. Enterprise/Edu admins and owners can create and test; admins can grant creation rights to selected members, and only admins/owners publish. This does not document personal Free, Go, Plus or Pro eligibility for custom MCP connections.
- **Authentication:** the current custom MCP guide lists OAuth, no authentication, and mixed authentication. For OAuth, ChatGPT can use Client ID Metadata Documents when the authorization server advertises support and the creator chooses CIMD, or Dynamic Client Registration when configured. Static credentials are used when supplied. The documentation also describes refresh-token requirements and recommends checking offline_access support in authorization-server metadata.
- **Transport:** the current guide lists SSE and streaming HTTP for custom MCP servers.
- **Write confirmation:** ChatGPT may ask for confirmation before write or modify actions based on app permissions and action context. This is contextual, not a guarantee that every write call always receives a prompt. Admins can control available tools and permissions for supported workspaces.
- **Conclusion for GuardianEye:** do not plan on using a custom GuardianEye MCP app from the ChatGPT iOS or Android app. Keep the GuardianEye native mobile app as the supported phone experience. ChatGPT custom MCP remains a possible web-only client for eligible workspaces, subject to workspace admin policy and GuardianEye's own authorization checks.

Conclusion: Claude is the confirmed fit (OAuth, public 443, mobile named as a surface). ChatGPT is a later, unconfirmed option. Both clients expect the MCP server to be an OAuth resource server with discovery metadata, which matches the MCP specification (2025-06-18 and later).

## 4. Gateway options

Option A: IBM mcp-context-forge. Documented: JWT bearer auth, SSO tutorials (Google, Entra, Keycloak, Okta, generic OIDC), Streamable HTTP, Docker, a Windows PowerShell quick start. Not confirmed in the pages read: that it serves RFC 9728 protected-resource metadata and the 401 `resource_metadata` challenge that Claude requires, whether its SSO is for admin UI login or for MCP client tokens, or its maturity (the repository shows release-candidate tags). It adds Python, PostgreSQL and Redis to a stack that ADR-0011 wants kept small. It federates multiple Lenses, which is its real value once there are several.

Option B: small ASP.NET Core Streamable HTTP host for the Lens. Use the C# MCP SDK's ASP.NET Core HTTP transport (package name and exact API to be verified), add JWT bearer validation against the chosen IdP (issuer, audience, expiry, scopes), serve the protected-resource metadata, and map the validated `iss`+`sub` to a household Person. This matches ADR-0012 directly, keeps identity in the same process that authorizes data, and suits a single Lens. Trade-off: you own the OAuth resource-server code, and with several Lenses you would later need a front door (this could then be ContextForge or a YARP-style proxy).

Option C: static bearer header in Claude. Simplest, no IdP, but it is a shared-style secret, cannot support ChatGPT as confirmed, and conflicts with ADR-0002 and 0012 unless formally re-reviewed.

Opinion: start with B for the Pets Lens, read-only tools only, to prove the full phone flow. Revisit ContextForge when a second Lens exists, and only after confirming it can emit RFC 9728 metadata and validate IdP tokens for MCP clients.

## 5. Identity provider

Requirements from the clients: OIDC discovery, PKCE S256, JWT access tokens with a verifiable audience, and either DCR/CIMD or a pre-registered client the user can enter in the connector dialog. Both household members need separate accounts.

- Auth0 (hosted): documented MCP-resource setup (audience, resource-parameter compatibility profile, include issuer in authorization responses, domain-level connections) and a Google social connection. Auth0's Free tenant limit is 10 applications. Claude can use its published CIMD identity to avoid creating a fresh DCR application on each connector authorization attempt; Auth0's dynamic CIMD support entered Early Access in October 2026 and requires tenant configuration. See the operational setup and verification steps in [operations.md](../operations.md#prevent-claude-connector-retries-from-filling-the-application-limit). A pre-registered client remains the fallback if CIMD is unavailable.
- Google sign-in directly: not recommended as the authorization server. I could not confirm it supports DCR/CIMD, RFC 8707 audiences, or JWT access tokens suitable for audience validation. Google is better used as a login method behind a broker such as Auth0.
- Microsoft Entra: needs an Application ID URI registration (per Anthropic docs), no DCR, and a tenant to manage. More setup than needed.
- Self-hosted (for example Keycloak): full control and no third party, but one more service to run, patch and back up on the home PC, plus it must be reachable from Anthropic's range, so it would also need to be exposed.

Opinion: Auth0 with Google login for the two adults is the simplest to reach a working phone flow. Verify free-tier terms and the settings above before committing.

## 6. Recommendation (opinion)

1. Keep the Pets Lens stdio and local-only until Steps 4 to 8 are done.
2. Build a separate ASP.NET Core Streamable HTTP host (new project, do not alter the stdio path) exposing only the 5 read-only tools first. Exclude `import_document` from any remote build permanently, or replace its path argument with an upload that is constrained to a quarantine folder.
3. Use Auth0 plus Google login, Funnel on 443 exposing only that host, Claude as the first client.
4. Add write tools only after per-user authorization and audit logging exist.

## 7. Step list

Steps marked USER ONLY need the user's own account, approval or decision. None have been performed.

1. USER ONLY, decide: confirm Claude (individual plan with custom connectors) as the first phone client, and whether ChatGPT is in scope at all. Confirm the plan tier of each household member.
2. USER ONLY, decide: accept the data-egress reality in ADR-0011 (results returned to a cloud AI service leave the home PC) and agree it with the second household member.
3. USER ONLY, decide: Gateway option (A, B or C above). Default recommendation is B.
4. USER ONLY, create account: an identity provider tenant (recommended Auth0) and a Google-based login for each of the two people. Do not share credentials with Claude Code.
5. Engineering (needs approval to start): new HTTP host project with JWT validation, protected-resource metadata, 401 challenge, read-only tool allowlist, iss+sub to Person mapping, audit log with no token logging. Add tests for 401 without a token, wrong audience, expired token, and unmapped subject.
6. Engineering: write an ADR recording the chosen Gateway, IdP, and the read-only-first and `import_document` exclusion decisions.
7. USER ONLY, install: Tailscale for Windows on the host, then sign in with an account the user controls. USER ONLY, decide: whether the household uses a dedicated tailnet.
8. USER ONLY, approve in the Tailscale admin console: enable MagicDNS and HTTPS certificates (accepting that machine names appear in public Certificate Transparency logs; rename the machine first if its name is sensitive), and approve the `funnel` node attribute in the policy.
9. USER ONLY, run in an Administrator console when ready: start Funnel for the HTTP host only on port 443. Confirm no other port or service is published, and that PostgreSQL, document storage and the stdio Lens remain private.
10. Host hardening checks: Windows power plan set to never sleep on AC, service auto-restart, Windows Update active hours, and Windows firewall unchanged (Funnel needs no inbound router or firewall port).
11. USER ONLY, on each phone: add the custom connector in Claude using the Funnel URL, complete the Google sign-in, and run a read-only query. Confirm each person sees only records they are granted, and that revoking one person in the IdP blocks that person.
12. Security review before real data: token lifetime and refresh behavior, rate limiting on the public endpoint, log review, and a documented way to turn Funnel off quickly.

## 8. Open questions

- Does the Claude mobile app offer the add-connector flow, or must connectors be added on claude.ai and then used on the phone? (Docs imply the latter; unconfirmed.)
- Does ChatGPT mobile use developer-mode connectors, and on which plans? (Not confirmed from official docs.)
- Does ContextForge serve RFC 9728 metadata and accept third-party IdP tokens for MCP clients? (Not confirmed.)
- Exact API surface of the C# MCP SDK for HTTP transport and its built-in authentication helpers in version 2.4.0. (Verify before estimating.)
- Auth0 free-tier limits and whether its settings satisfy Claude's single-`authorization_servers` and discovery requirements.
- Funnel bandwidth limits and its beta status for an always-on personal use case.
- Is the "my records" model needed for pets (a household-shared domain), or is household membership enough for this first Lens?
- Does the host machine name contain anything sensitive, given Certificate Transparency publication?

## 9. Sources

- Tailscale Funnel: https://tailscale.com/kb/1223/funnel
- Tailscale HTTPS certificates: https://tailscale.com/kb/1153/enabling-https
- Tailscale Serve: https://tailscale.com/kb/1242/tailscale-serve
- Claude, custom connectors via remote MCP (support): https://support.claude.com/en/articles/11175166-get-started-with-custom-connectors-using-remote-mcp
- Claude, add a connector that is not in the directory: https://claude.com/docs/connectors/custom/remote-mcp.md
- Claude, authentication for connectors: https://claude.com/docs/connectors/building/authentication.md
- Claude connector building overview (search result, transport deprecation note): https://claude.com/docs/connectors/building.md
- OpenAI, Connecting custom MCP servers in ChatGPT (checked 2026-12-16): https://help.openai.com/en/articles/12584461-connecting-custom-mcp-servers-in-chatgpt
- OpenAI, Add a custom MCP server: https://developers.openai.com/api/docs/guides/custom-mcp-server
- OpenAI MCP servers guide: https://developers.openai.com/api/docs/guides/tools-connectors-mcp
- MCP authorization specification: https://modelcontextprotocol.io/specification/2025-06-18/basic/authorization
- IBM ContextForge docs and repository: https://ibm.github.io/mcp-context-forge/latest/ and https://github.com/IBM/mcp-context-forge
- Auth0 MCP authorization quickstart: https://auth0.com/ai/docs/mcp/get-started/authorization-for-your-mcp-server
- ASP.NET Core authentication overview: https://learn.microsoft.com/en-us/aspnet/core/security/authentication/

Claims marked unconfirmed come from search-result summaries or third-party pages, or were absent from the official pages read, and should be verified before relying on them.
