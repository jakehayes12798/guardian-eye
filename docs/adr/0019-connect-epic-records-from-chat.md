# Connecting Epic records from chat

- Status: Accepted
- Date: 2026-12-08
- Builds on: ADR-0005 (secrets via Bitwarden), ADR-0016 (gateway hosts lenses in-process), ADR-0017 (accounts, guardianship, grants), ADR-0018 (Health Lens)

## Context

Connecting a person's Epic record for passive refresh (`--epic-connect`) needed the person at the host PC: the sign-in listens on localhost and the command line runs there. ADR-0017 kept creating grants local-only, and the Health Lens admin tools were marked LOCAL ONLY, so that a prompt hidden in a document or web page could not widen access or add sources through a phone assistant. The result was that a spouse, or a parent connecting a child, had to sit at the PC.

Connecting is different from sharing. It adds nothing to who can see a record: it lets the person's own health system feed the person's own records. What needs protecting is the sign-in itself (a code, a token and the client secret) and who may start it.

## Decision

A remote tool, `start_epic_connection`, lets a signed-in person connect their own record, or a child's record when they are an active guardian, from chat. The sign-in is finished by the server, so no credential passes through the assistant.

1. **Start.** The tool takes the person (name or `me`), a provider that already exists, and the health system's Epic FHIR R4 address. It creates a pending sign-in held in the server's memory: a PKCE verifier, a one-time unguessable `state` (192 bits), the person, the provider, the FHIR address, which client secret id to use, and an expiry of 10 minutes. It returns only the health system's authorize link. The verifier stays on the server.
2. **Sign in.** The person opens the link on any device and signs in with their own MyChart login. Epic redirects to the gateway's `/epic/callback`.
3. **Finish.** The callback consumes the `state` once, exchanges the code at the token endpoint with the client secret read from Secrets Manager, then runs the existing connection path (save the refresh token, record the connection and its secret id, fetch, import). The browser shows a plain page. A `state` the server did not issue is handed on to the local listener as before, so `--epic-connect` keeps working.

**Safeguards.**

- Caller authority: the caller must be the person or an active guardian (`CanManageAsync`). Full reach is not enough, because a person who was shared another person's records with sensitive access still cannot connect them. The check runs when the link is made and again when Epic returns, so a guardianship that ends in between stops the connection. Starting is written to the access log, allowed or denied.
- Fixed destinations: only health systems listed in the server's Epic settings can be connected, each with its own client secret id. The assistant supplies an address that must match a listed one; it never chooses where the client secret is sent or which secret is used.
- One-time, short-lived state: reuse, expiry and unknown values are refused. A new link for the same person and provider cancels the earlier one, and the number of waiting sign-ins is capped. Spent values are remembered for an hour so a person with an old link sees "expired or already used" instead of a dead redirect.
- No credentials through the assistant: the tool result and the page hold no code, token, verifier or secret. A wrong state, an error from Epic and a failed exchange show a generic message; details go to the server log without credentials.
- Anonymous route, kept cheap: the callback is rate limited for the whole gateway, and an unknown state costs one dictionary lookup and the same redirect as before.
- Access: `start_epic_connection` is on the gateway allow-list for write access only.
- Serialization: finishing takes the same machine-wide lock as `--epic-connect` and `--epic-sync-all`, because Epic rotates refresh tokens.

**Operational consequences.** The gateway now needs what the Health Lens CLI had: the `bws` CLI and `BWS_ACCESS_TOKEN`, the Epic settings (`ClientId`, `RedirectUri`, `TokenProjectId` and the `Systems` list), and write access to the Pending, Processed and `health` folders of the document root. Each confidential portal system has its own client secret id; public PKCE clients have no client secret. The owner has decided to delete two legacy Epic client-secret entries and not maintain a shared/default Epic secret. The installer copies configured ids into the locked-down settings file and puts the machine-account token there too (readable by SYSTEM, Administrators and the service only). That widens what the gateway process holds: a compromise of the gateway can now read the Epic client secret and refresh tokens, where before only the PC's own session could. See docs/operations.md.

Pending sign-ins live in memory. A gateway restart cancels them, which only means asking for a new link.

## Still local-only

Sharing (`share_health_data`), registering providers (`add_health_provider`) and file import (`import_health_file`) stay local-only. This ADR loosens connection setup and nothing else.

## Consequences

- A person can connect from a phone without the host PC, and a parent can connect a child.
- The assistant can start a sign-in only for someone the caller may connect, and only for a listed health system, so a hidden instruction cannot point the sign-in or the client secret anywhere new. It can still ask a person to open a link; the person approves on Epic's own page, which names the app.
- The live round trip through the gateway is covered by unit tests with Epic stubbed. It has not been run against a real health system.
