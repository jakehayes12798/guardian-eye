# The gateway gets its own, narrower Secrets Manager credential

- Status: Accepted

Amends [ADR-0005](0005-secrets-via-bitwarden-on-host.md). That ADR said only the one machine running the Lenses and the Gateway needs a Secrets Manager machine-account token. It still does, but the machine now holds two.

## Context

The gateway is the only component reachable from the internet. Until now it ran on the same all-access machine-account token as the host's own scripts and Lenses, copied into its settings file, so a compromise of the gateway process would have exposed every secret in the project, not just the ones the gateway uses. A copy of the broad token also sits in the host user's environment (Issue #146, from the 2026-12-09 security audit).

## Decision

- **Two machine accounts, two projects.** The host account keeps reaching the host project and the gateway project. A separate gateway account reaches only a project that holds the secrets the gateway reads or creates: the document encryption key, the Plaid and health portal client credentials, and the per-connection refresh and access tokens. The database connection secret stays in the host project because the installed gateway connects with its own database role and never reads it.
- **The settings file carries only the gateway's token**, under one key, `GuardianEye:Secrets:BwsAccessToken`. The earlier per-feature copies are still read so an old settings file keeps working until the installer runs again.
- **The installer never falls back to the host token.** It takes the gateway token through `-GatewayBwsAccessToken` or `GUARDIANEYE_GATEWAY_BWS_ACCESS_TOKEN`, refuses to run when a configured integration needs Secrets Manager and none was given, refuses a gateway token equal to the host token, and refuses to write the host token anywhere in the settings. `-UseHostBwsToken` is an explicit, loudly warned escape hatch for the transition.
- **A configured token wins over `BWS_ACCESS_TOKEN`** in the gateway process. Before, a variable already set in the service's environment (for example a machine-wide one) would have silently beaten the settings file.
- **Access is verified, not assumed.** `GuardianEye.Gateway --verify-secrets-access`, wrapped by `scripts/verify-gateway-secrets-access.ps1`, runs `bws` as the gateway token against the installed settings and reports pass or fail for: the token differs from the host token, it sees exactly one project, it reads every configured secret and each is in the gateway project, and it is refused a secret outside that project. It never reads a secret's value into its output.

## Consequences

- A compromised gateway reaches only the gateway project. Its token can be rotated without touching the host's tools, and the reverse.
- Moving the secrets, creating the machine account and revoking tokens happen in Secrets Manager and are done by the operator; the runbook in `docs/operations.md` lists the steps.
- Free-tier limits: ADR-0005 counted three machine accounts and three projects. Two of each are now in use by GuardianEye.
- Removing the broad token from the user environment is only partly possible: tools started outside the repository's scripts (the local Lenses launched by an MCP client) read it from their environment. The runbook says which is which.
- The document encryption key lives in the gateway project, so the gateway's token can read it by design. It is the one gateway secret whose loss cannot be repaired by reconnecting a provider.
