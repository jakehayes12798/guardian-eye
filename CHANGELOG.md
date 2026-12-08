# Changelog

Newest first. Changes merged since the last release sit under **Unreleased**; each dated section below is a past release. Sections before the first tagged release are grouped by the date their changes reached `main`.

**Releases:** the project uses calendar versions (`vYYYY.MM.DD`). A release is cut weekly (Monday) when `main` has changes, or sooner after a roadmap milestone closes: rename **Unreleased** to the version and date, add a fresh empty **Unreleased**, tag the commit, and publish a GitHub Release with that section as its notes. Add each entry in the pull request that makes the change.

Entries before 2026-12-07 are sparse: most early work (the Pets and Health Lenses, the gateway, backups) lives in the git history and the ADRs rather than here.

## Unreleased

### Added
- `SECURITY.md` (how to report a vulnerability privately, scope) and `CONTRIBUTING.md` (conventions, build and test, keeping private data out of the public repo).
- Tests (#26): `MemberIsolationTests` prove through the health tools that a member with no grant is refused by every tool that names another person, never sees them in their own views, cannot import for or share another person's records, cannot revoke a grant that is not theirs, and that an unlinked login sees nobody.
- `scripts/auth0-claude-clients.ps1`: checks whether the Auth0 tenant advertises CIMD, counts application slots and lists Claude connector registrations, and deletes only named, confirmed-Claude ones (dry run by default for the list; per-delete confirmation).
- Health Lens: connect an Epic record from chat. The `start_epic_connection` tool (the person, or a guardian
  for a child) returns a one-time sign-in link; the gateway's `/epic/callback` finishes the sign-in with the client
  secret from Secrets Manager and runs the same connection path as `--epic-connect`, so no password, code or token
  passes through the assistant. See [ADR-0019](docs/adr/0019-connect-epic-records-from-chat.md) and the operations guide
  for the gateway settings it needs.

### Changed
- Line endings are LF everywhere: `.gitattributes` (`* text=auto eol=lf`) and `.editorconfig` (`end_of_line = lf`). The repository already stored LF, so no files change.
- Documented using Claude's stable published CIMD identity with Auth0 to avoid repeated DCR application creation, including tenant prerequisites, safe cleanup of known duplicates, rollback, and sign-in verification. Auth0 dynamic CIMD is currently Early Access.
- The shared database connection string is resolved in one place (`DatabaseConnection.Resolve` in GuardianEye.Core) for the Pets Lens,
  the Health Lens and the gateway: an explicit `GuardianEye:Database:ConnectionString` wins (the installed gateway service's own role),
  otherwise the string is read from Bitwarden Secrets Manager using `GuardianEye:Database:ConnectionStringSecretId`. The id (not a secret) is
  kept in one user-level environment variable, `GuardianEye__Database__ConnectionStringSecretId`, so no project reads another's User Secrets. The setup, backup, restore and test-database scripts read it the same way.

### Fixed
- Health Lens: an import that fails part-way now marks its ingest run `failed` (with the error type and the counts so far) instead of leaving it `running` forever. Records saved before the failure are kept (ADR-0009).
- `restore-test.ps1` compared row counts only for the `core` and `pets` schemas, so the restore test never covered Health records. It now compares every non-system schema, including any added later.
- Logging: the "Request starting" and "Request finished" lines for `/epic/callback` are no longer written. ASP.NET put the
  whole query string in them, which held Epic's one-time authorization code and the sign-in state.

## 2026-12-07

### Added
- Documented Aisle Planner's integration limits in the README's new "Vendor integration
  notes" section, after an email exchange with their support team: no public/private API
  and no OAuth for couple/client accounts; their only supported integration (Zapier)
  exposes exactly three coarse triggers (new lead, new project, payment paid) and nothing
  for budget, vendor, invoice, timeline, or checklist/task data. A Wedding/Events Lens is
  blocked on their API roadmap, which they gave no timeline for.
- Added the Aisle Planner integration investigation
  ([docs/architecture/aisle-planner-integration.md](docs/architecture/aisle-planner-integration.md)):
  an export-first, read-only import MVP (budget spreadsheet, timeline PDF) as the only
  practical path while no client-account API exists.
- Added a household intelligence roadmap proposal
  ([docs/roadmap/household-intelligence.md](docs/roadmap/household-intelligence.md)).
- Documented recovering from Tailscale's `NoState` in the operations guide.

## 2026-12-04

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
