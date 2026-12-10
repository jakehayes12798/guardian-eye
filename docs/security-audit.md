# Security audit

**Status:** Draft, first audit round, 2026-12-09. Written with AI assistance from a static review of the code, configuration and automation. It is not an independent assessment or a penetration test, and a human should review it.

This page explains which parts of GuardianEye were reviewed for ways an attacker could get in or secrets could leak, and the kinds of protection in place. It deliberately stays at the level of categories: no addresses, account names, file locations or step-by-step detail appear here, and open findings are tracked as Issues with the `area:security` label and are not described on this page until they are fixed. To report a problem, follow [SECURITY.md](../SECURITY.md).

## What was reviewed

| Surface | What was checked | Protections in place |
|---|---|---|
| The public entry point | Which requests need sign-in, and how tokens are validated | Every data request needs a signed-in, allow-listed person. Tokens are checked for issuer, audience and expiry. The only requests that do not need sign-in are the provider sign-in and link callbacks and a basic health check. Those are rate limited, and each accepts only a one-use, short-lived value the server issued. |
| Who can see what | How access is decided for each tool | Per-person records, guardianship and explicit grants. Tools are allow-listed by access level. Tools that read local files, widen sharing or edit and delete records are not available remotely. Tests check that one member cannot read another's records. |
| Secrets | Where secrets live and what can leak them | Secrets are kept in a secrets manager. Configuration holds only identifiers, not values. The repository is scanned for committed secrets, and none were found. Passwords are prompted for and not stored. The service's own settings are readable only by the service and administrators. |
| Connections to health systems and banks | The sign-in and token handling for each provider | Standard authorization flows with proof keys where the provider supports them. One-use, short-lived state values. A fixed list of destinations, so an assistant cannot point a secret at an arbitrary server. Provider webhooks are accepted only with a valid signature. Tokens and codes are never shown to the assistant. |
| The database | How the service connects and how queries are built | The service uses its own least-privilege database role, separate from the administrator's. Application queries go through the data framework, not hand-built SQL. Schema changes are made through versioned migrations. |
| Imports and files | How files reach the system | Imports read only from a staging folder, file names are checked against path tricks, and each import records its source. |
| Logging and audit | What is recorded, and whether sensitive values are kept out | Every tool call is recorded with who called it and whether it succeeded, without the request or the result. Sign-in secrets are filtered out of logs. |
| Backups | Whether data survives and stays private | Backups are encrypted before they leave the machine. |
| Software supply chain | How code and dependencies are kept safe | Code scanning, secret scanning and dependency alerts are enabled, and installed packages are checked for known vulnerabilities. Automation uses least-privilege permissions and pins third-party actions to exact versions. Changes are merged by squash after automated code review and passing checks. |
| The host and deployment | How the service runs | The service runs as a limited account, listens only on the local machine, and is published through a managed tunnel. Settings that differ between machines are not stored in the repository. |

## How the checks were done

- Reading the code paths that handle sign-in, tokens, access decisions, file handling, logging and provider connections.
- Searching the repository and its history for key material and credential patterns.
- Checking the repository's scanning and alert results and running a vulnerable-package check.
- Reviewing the automation workflows and the deployment scripts.
- Inspecting how the running service is configured on the host.

## What this audit did not cover

- Active testing of the live service, such as probing it from outside.
- A review of the identity provider's own tenant settings.
- Hardening of the operating system beyond how this application is installed.
- A line-by-line review of every tool's authorization. The automated tests cover part of it.

## Keeping it current

The audit is repeated after major changes (a new Lens, a new provider connection or a change to sign-in) and findings are tracked as Issues until fixed. This page is updated when a finding is closed or a new surface is added.
