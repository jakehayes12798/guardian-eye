# Changelog

## Unreleased

### Changed
- Renamed the product and repo from Guardian Gaze to **GuardianEye**, and restructured the
  single-project Bills scraper into a multi-project layout that matches the architecture
  recorded in `CONTEXT.md` and `docs/adr/`:
  - `GuardianEye.Core` — shared library (Bitwarden Secrets Manager configuration provider,
    Serilog setup). Domain-agnostic; grows as more Lenses are added.
  - `GuardianEye.Lens.Bills` — the bill-tracking MCP server (formerly the whole repo).
    `IGuardianEye`/`GuardianEyeBase` renamed to `IBillSource`/`BillSourceBase` per
    [ADR-0004](docs/adr/0004-sources-have-no-shared-interface.md); the orchestrator class
    renamed `GuardianGaze` → `BillsOrchestrator`, resolving the old namespace/class name
    collision.
- Switched secret resolution from an unlocked Bitwarden CLI (`bw`) session to **Bitwarden
  Secrets Manager** machine-account tokens via the `bws` CLI, per the revised
  [ADR-0005](docs/adr/0005-secrets-via-bitwarden-on-host.md). Config keys moved from
  `GuardianGaze:*` to `GuardianEye:Lens:Bills:*`.
- GitHub repo renamed `guardian-gaze` → `guardian-eye`.

### Notes
- `SecretsManagerConfigurationProvider`'s parsing of `bws secret get`'s output assumes a JSON
  envelope with a `value` field — this has not been independently verified against a live
  `bws` run and should be checked by hand before relying on it in production.
- `Program.cs`'s `SecretMappings` use placeholder secret-ID GUIDs; replace them with real
  Secrets Manager secret IDs once those secrets exist in your account.
