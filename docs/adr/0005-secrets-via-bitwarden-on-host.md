# Secrets resolved from Bitwarden on the host machine, no new secret store

Every secret GuardianEye needs — each Lens's own provider credentials (FirstEnergy,
Plaid, ...) and the Gateway's own bearer token that authenticates incoming client
calls — is read from Bitwarden via the `bw` CLI, exactly as
`BitwardenConfigurationProvider` already does for Bills today. Only the one machine
running the Lenses and the Gateway ever needs to resolve a secret; nothing is
duplicated into the repo, the Gateway's config, or any client (Claude, ChatGPT).

The one real difference from today: Bills ran on demand (a console run, or a fresh
MCP child process per client launch), so a short-lived `bw unlock` right before
running was enough. Lenses and the Gateway are now long-running services, so the
unlocked vault session (`BW_SESSION`) needs to persist across a longer process
lifetime — Jake unlocks the vault once and feeds that session into the services'
environment at startup; a reboot or session expiry means re-unlocking before secrets
resolve again.

Considered: Bitwarden Secrets Manager (a separate product built for exactly this —
machine/service-account access without a human-unlocked session) — more correct for a
24/7 service, but a new product/cost to adopt. Rejected for now given this is a
personal project at a scale where the manual-reunlock friction is tolerable; worth
revisiting if that friction becomes annoying.
