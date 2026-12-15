# Secrets resolved via Bitwarden Secrets Manager, not an unlocked CLI session

- Status: Accepted (amended by [ADR-0025](0025-gateway-secrets-access.md): the gateway now has its own, narrower machine account)

Every secret GuardianEye needs — each Lens's own provider credentials (FirstEnergy,
Plaid, ...) and the Gateway's own bearer token that authenticates incoming client
calls — is read from Bitwarden **Secrets Manager** via a machine-account access token.
Only the one machine running the Lenses and the Gateway ever needs that token;
nothing is duplicated into the repo, the Gateway's config, or any client (Claude,
ChatGPT).

This supersedes the personal-vault `bw unlock` approach (`BitwardenConfigurationProvider`,
still what Bills uses today) that this ADR originally recorded. The reason to move:
a `bw unlock` session has no built-in expiry timer, but it dies the moment the host
reboots — the environment variable holding it is gone — which is a real risk for a
service meant to be reachable while Jake is away from home, since recovering from
that means being physically there (or otherwise remoted in) to re-unlock. Secrets
Manager's machine-account tokens have no unlock state to lose at all: issued once,
default to never expiring, revocable anytime.

Secrets Manager is free at the scale this needs — its free tier (3 machine accounts,
2 users, 3 projects, unlimited secrets) comfortably covers every Lens plus the
Gateway's own token, standalone, with no paid password-manager plan required.
