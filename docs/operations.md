# GuardianEye operations guide

This guide describes the operational behavior and recovery steps for a GuardianEye host. Confirm environment-specific settings against the host configuration before making changes. For installing and using the native phone app, see the [household mobile setup guide](household-mobile-setup.md).

## 1. What is running, and where

| Piece | What it does | Where it lives |
|---|---|---|
| PostgreSQL 17 | Holds all records (schemas `core`, `pets`, `health`) | Windows service `postgresql-x64-17`, port 5432 (local only) |
| Gateway | The remote entry point; checks the sign-in token, then runs the Pets and Health tools | Windows service `GuardianEyeGateway`, listens on `127.0.0.1:5180` |
| Tailscale Funnel | Publishes the gateway on the internet over HTTPS | `https://<host-label>.<tailnet-domain>.ts.net` forwards to `http://127.0.0.1:5180` |
| Auth0 | Signs people in (Google) and issues tokens | Tenant `<auth0-tenant>.auth0.com` |
| Pets Lens (local) | The same tools for Claude Code on the host, no sign-in | Published to `<PetsLensDir>` |
| Health Lens (local) | Health tools for Claude Code on the host, including the local-only import and sharing tools | Published to `<HealthLensDir>` |
| Document store | Original PDFs and call recordings, named by SHA-256 hash | `<DocumentRoot>` (`Pending`, `Processed`, `pets`, `health`, `recordings`) |
| Backups | Nightly dump plus encrypted off-site copy | `<LocalBackupDir>` and Google Drive folder `<backup-folder>` |

How a phone question flows: phone AI app, then Auth0 sign-in, then Funnel, then the gateway (checks the token and the allow-list), then the Pets tools, then PostgreSQL.

Useful paths:

- Gateway program: `<InstallDir>`
- Gateway settings: `<ConfigDir>\gateway.settings.json` (readable only by SYSTEM, Administrators and the service)
- Logs: `<LogDir>` (`guardianeye-gateway.log`, `guardianeye-backup.log`)
- Repo: `<repo-folder>`

Production gateway logs default to Information, with ASP.NET Core and EF database-command categories at Warning to keep imports readable. For temporary troubleshooting, set `GuardianEye:Logging:MinimumLevel` to `Debug` in the Gateway User Secrets and rerun `scripts/install-gateway-service.ps1 -SkipPublish`; remove the setting and rerun the installer when finished. The setting is copied into the protected service configuration file.

The installer and Lens publish scripts remove inherited folder grants from published programs. SYSTEM and Administrators retain full control. The gateway service can read and run its own program, read its settings and documents, write its logs, and (when chat-based health connections are configured) modify the document `Pending`, `Processed`, and `health` folders. The interactive account used to publish and run the Lenses can modify the Lens folders, documents, logs, and backups; it has read access to the Gateway program folder. The service has no backup access, and the interactive account has no access to the gateway's settings folder, which holds the service's secrets. The backup task tries to reapply the backup-folder and backup-log ACLs each run; if it cannot (for example a folder created by an elevated process), it logs a warning and still takes the backup. Permissions are set by `scripts/set-private-folder-acl.ps1`, which writes the allowed entries before removing inherited ones so a failure never leaves a folder locked; `scripts/test-private-folder-acl.ps1` checks it in a temporary folder (no elevation needed).

## 2. The scripts

### Host folder options

The gateway installer accepts `-InstallDir`, `-ConfigDir`, `-LogDir`, and
`-DocumentRoot`. Select paths for the host and reuse them on each release. For
example:

```powershell
.\scripts\install-gateway-service.ps1 -InstallDir "$env:USERPROFILE\GuardianEye\gateway" -ConfigDir "$env:ProgramData\GuardianEye\service-settings" -LogDir "$env:LOCALAPPDATA\GuardianEye\logs" -DocumentRoot "$env:USERPROFILE\GuardianEye\documents"
```

`republish-all.ps1` accepts the same gateway folders plus `-PetsLensDir` and
`-HealthLensDir`. A full release sends the selected log and
document folders to the migration process and installer. `backup-guardianeye.ps1`
accepts `-LocalDir`, `-DocumentRoot`, `-LogDir`, and `-PgBin`. When registering a
backup task, it saves the selected folder and PostgreSQL options in the task.
Individual Lens publish scripts already accept `-Output`. Pass a folder option only
when changing it: a passed `-DocumentRoot` overrides the
`GuardianEye:Documents:Root` User Secret, and an omitted option keeps using the
secret (or the default). The standalone Pets, Health and Bills Lens programs still
write their own logs to `<LogDir>`; only the Gateway and backup log folder
is configurable today.

All are in `scripts/`. They work in Windows PowerShell 5.1 and PowerShell 7. Run from the repo folder.

| Script | When to use it | Needs |
|---|---|---|
| `setup-pets-database.ps1` | Once, on a new machine: creates the database and the `guardianeye` role, saves its connection string in Bitwarden Secrets Manager, applies migrations | The `postgres` password, a configured BWS machine account and CLI, and browser access to the GuardianEye Bitwarden project |
| `install-gateway-service.ps1` | After changing gateway code, after changing Gateway User Secrets, or after any new migration. Add `-SkipPublish` if only settings or grants changed. `-DryRun` previews. `-Uninstall` removes the service only | An elevated terminal, `BWS_ACCESS_TOKEN` (the host's token, to read the database secret), the gateway's own token in `-GatewayBwsAccessToken` or `GUARDIANEYE_GATEWAY_BWS_ACCESS_TOKEN` (see [Gateway secrets access](#gateway-secrets-access)), `bws` on PATH, the shared database secret ID in Pets or Gateway User Secrets, and the `postgres` password |
| `republish-all.ps1` | Checks Gateway BWS secret and project IDs, asks for the `postgres` password, builds, stops the gateway and local Lenses, and applies core, Pets, Health and Finance migrations. Publishes and restarts the gateway with refreshed database grants before replacing the Lens builds. A failed migration stops the release. Partial runs with `-SkipGateway` or `-SkipLenses` skip migrations. | An elevated terminal and the prerequisites for `install-gateway-service.ps1`. Reconnect the Lenses with `/mcp` afterwards. |
| `verify-gateway-secrets-access.ps1` | After installing with a new gateway token, after moving secrets between projects, and after rotating either token. Proves the gateway token reads what the gateway needs and is refused everything outside its project; never prints a value | An elevated terminal, the installed gateway, `bws` on PATH, and ideally `BWS_ACCESS_TOKEN` |
| `publish-pets-lens.ps1` | After changing Pets Lens code, so Claude Code gets the new tools | Stop the running Lens first (see section 6) |
| `publish-health-lens.ps1` | After changing Health Lens code; then `claude mcp add guardianeye-health -- dotnet <HealthLensDir>/GuardianEye.Lens.Health.dll` once (replace the placeholder with the host's Lens folder) | Stop the running Lens first |
| `create-test-database.ps1` | Once, to create the scratch database the tests use; `-Run` also runs the tests | The `postgres` password |
| `backup-guardianeye.ps1` | Runs nightly. Run by hand any time. `-SkipUpload` makes a local dump only. `-Register` creates the nightly task, `-Unregister` removes it | rclone configured (section 4) |
| `restore-test.ps1` | Monthly, and after big changes. Proves the newest off-site backup restores | The `postgres` password |
| `setup-bitwarden-secrets-manager.sh` | Only if Bitwarden Secrets Manager is adopted (ADR-0005) | Not in use today |

Before a Gateway republish, `republish-all.ps1` checks its maintained list of BWS IDs against Gateway User Secrets. It prompts for missing IDs for the database and any configured health portal or Plaid integration, then saves each answer to Gateway User Secrets. Enter the Bitwarden secret ID or project ID, never the credential value; input is hidden and values are not printed. Use `-RepromptAllSecrets` to enter every applicable ID again, including IDs already set. Blank input or cancellation stops before the script asks for the PostgreSQL password, stops services, or runs migrations. Keep `scripts/gateway-secret-prompts.ps1` in sync with Gateway BWS ID requirements when adding or changing an integration.

The full `republish-all.ps1` run interrupts the gateway and local Lenses while migrations and publishing finish. It uses the installer's database secret ID and rejects direct connection-string overrides, which could target a different database. Confirm a usable backup before a migration that changes or removes existing data. If a migration fails, leave the gateway stopped until the schema and recovery plan are checked. Earlier schemas in the same run may already have migrated.

The Lens publishers build fresh copies beside their installed folders, then swap them into place. If Windows blocks the swap, close any connected MCP clients and retry. The previous Lens stays at its original path or at the backup path printed in the error if restoring it also failed. Once the gateway has restarted and passed its health check, retry only the Lenses with `./scripts/republish-all.ps1 -SkipGateway`.

## 3. Secrets: where each one lives

| Secret | Where | If lost |
|---|---|---|
| Database connection used to provision the app roles | Bitwarden Secrets Manager secret `GuardianEye:Database:ConnectionString`; the secret's id (not a secret) is in the user-level environment variable `GuardianEye__Database__ConnectionStringSecretId`, which every Lens and the gateway read. The Gateway installer reads that shared connection to create its separate least-privilege `guardianeye_gateway` role, then stores that role's connection string in the protected Gateway settings file | Reset the source role in Postgres and update the BWS secret; re-run the Gateway installer if its provisioning access changed |
| Gateway settings (authority, audience, users) | User Secrets are the source of truth. The installer copies them into `<ConfigDir>\gateway.settings.json` | Edit User Secrets, then re-run the installer |
| The gateway's own Secrets Manager token | A separate machine account limited to the gateway project. Held in your password manager and in `GuardianEye:Secrets:BwsAccessToken` in the settings file. See [Gateway secrets access](#gateway-secrets-access) | Create a new token on the gateway machine account, re-run the installer with `-GatewayBwsAccessToken`, revoke the old one |
| `postgres` superuser password | Operator-held password manager. Never stored by these tools | Reset through PostgreSQL's documented procedure |
| rclone remotes `gdrive` and `gdrive-crypt` | `%APPDATA%\rclone\rclone.conf` | Re-run `rclone config` with the same crypt password and salt saved in Bitwarden, or the backups cannot be read |
| Google Cloud OAuth client for rclone | Google Cloud Console project (a Desktop app client, published "In production") | Create a new client and edit the `gdrive` remote. Files made by an older client id are invisible to a newer one (the `drive.file` scope), so re-upload and delete the old folder in Drive by hand |
| Auth0 allow-list | Auth0 Action `GuardianEye allow-list`, secret `ALLOWED_USERS` | Re-add the IDs (section 5) |
| Health portal client secrets and refresh tokens | Bitwarden Secrets Manager. Each confidential portal system has its own client secret and BWS ID in private per-system configuration. Public client IDs and redirect URIs belong in private app configuration. Do not configure a shared/default Epic client secret. One refresh-token secret per connection, is created and rewritten by the Health Lens | Regenerate a lost client secret in the matching portal app registration. A lost or expired refresh token means signing in again (from chat, or with `--health-connect`) |
| Plaid Production client secret and each linked bank's access token | Bitwarden Secrets Manager. Store only the confidential client secret as `Plaid:ClientSecret:Prod`; configure the public client ID directly in `GuardianEye:Plaid:ClientId`. The Gateway settings hold `ClientSecretSecretId`, `TokenProjectId`, `Environment` (`Production` by default; set `Sandbox` only for test data) and optionally `PublicUrl` (defaults to `Gateway:PublicUrl`, which must be https). One access-token secret per linked bank, named `Plaid:Item:<item id>`, is created by the Finance Lens when a link completes; the database holds only its id. Sandbox access tokens do not work in Production; link each bank again after switching environments | Regenerate the Production client secret in the Plaid dashboard and update the BWS secret value. A lost access token means linking that bank again (from chat) |

The Pets Lens, the Health Lens and a local gateway run all resolve the connection the same way, from one user-level environment variable, `GuardianEye__Database__ConnectionStringSecretId` (the secret's id, which is not a secret; `setup-pets-database.ps1` sets it). No project reads another project's User Secrets. Remove any old plaintext `GuardianEye:Database:ConnectionString` from a project's User Secrets with `dotnet user-secrets remove`. If both an explicit connection string and the id are present, the explicit string wins, which is how the installed gateway service uses its own least-privilege role. A newly set variable reaches programs started afterwards (restart Claude Code and the Lenses).

Check the id with `$env:GuardianEye__Database__ConnectionStringSecretId`; it is the Bitwarden secret ID, not the connection string. The Gateway settings file contains the generated password for its restricted database role; do not paste its contents anywhere.

### Naming secrets in Secrets Manager

Config and User Secrets refer to a secret by its id, never its name, so a name is only a label for people. Keep the labels predictable:

| Shape | Use | Examples |
|---|---|---|
| `<Service>:<Environment>:<Field>` | One account per service | `Plaid:Prod:ClientSecret` |
| `<Service>:<Instance>:<Environment>:<Field>` | One account per instance of a service, such as a health system | `Epic:ExampleSystem:Prod:ClientSecret`, `Epic:ExampleSystem:NonProd:ClientSecret` |
| `<Service>:<Kind>:<id>` | Generated per record by the app | `Plaid:Item:<item id>`, `HealthConnection:RefreshToken:<id>` |
| `<Provider>:<Field>` | A login for a bill or account provider; no environment | `FirstEnergy:Password` |

Rules: the environment is always written out (`Prod` or `NonProd`), never implied by its absence. Words are PascalCase and separated by colons, the field is last, and a name never contains a secret value. Renaming a secret is safe because nothing looks it up by name; the id stays the same.

Keep any Bitwarden item that is referenced by a saved connection. The cutover preserves existing item IDs and new connections use the current naming convention. Public client IDs and redirect URIs are configuration values, not credentials.

### Gateway secrets access

*Draft for human review: this is security-relevant; check it against your own Secrets Manager setup before relying on it.*

The gateway is the only internet-facing component, so it gets its own, narrower Secrets Manager credential (Issue #146, [ADR-0025](adr/0025-gateway-secrets-access.md)). If the gateway process were compromised, the credential in its settings file must reach only the secrets the gateway needs, not the host's whole project.

**Two machine accounts, two projects.**

| | Host account (broad) | Gateway account (narrow) |
|---|---|---|
| Used by | The host's own tools: the installer, `republish-all.ps1`, `--migrate`, `--verify-setup`, `setup-pets-database.ps1`, the local Lenses, `sync-health-connections.ps1` | The `GuardianEyeGateway` service only |
| Token lives in | Your password manager, and `BWS_ACCESS_TOKEN` in the sessions that need it (optionally a DPAPI-protected file, below) | `GuardianEye:Secrets:BwsAccessToken` in `<ConfigDir>\gateway.settings.json`, readable only by SYSTEM, Administrators and the service. Never in the repository, User Secrets or the user environment |
| Reaches | The host project (read) and the gateway project (read and write: the Health Lens refreshes the same connection tokens from the host) | The gateway project (read and write) and nothing else |
| Write access needed for | Host-side token refresh in the gateway project | Saving the tokens the gateway creates when a bank or health record is linked from chat |

**What lives in the gateway project, and the setting that holds each id.** Create the project with a name of your choice and keep its id private.

| Secret | Setting holding its id (Gateway User Secrets) |
|---|---|
| Document encryption key | `GuardianEye:Documents:EncryptionKeySecretId` |
| Plaid client secret (and client id, if kept in Secrets Manager) | `GuardianEye:Plaid:ClientSecretSecretId`, `GuardianEye:Plaid:ClientIdSecretId` |
| Each health portal's client secret (and client id, if kept in Secrets Manager) | `GuardianEye:HealthSystems:Systems:<slug>:ClientSecretId`, `...:ClientIdSecretId`; the legacy shared `GuardianEye:HealthSystems:ClientSecretId` and `ClientIdSecretId` if still set |
| One refresh-token secret per health connection (created by the gateway) | The project is `GuardianEye:HealthSystems:TokenProjectId`; each secret's id is stored in `health.health_connection` |
| One access-token secret per linked bank (created by the gateway) | The project is `GuardianEye:Plaid:TokenProjectId`; each secret's id is stored in `finance.plaid_item` |

`GuardianEye:Plaid:TokenProjectId` and `GuardianEye:HealthSystems:TokenProjectId` must both be the gateway project's id: the gateway's secrets live in one project. Everything else stays in the host project, in particular the database connection secret (the installed gateway connects with its own `guardianeye_gateway` role from the settings file and never reads it), the bill-provider logins, and anything only the host's tools use. The verification below fails if a gateway secret is outside the gateway project or if the gateway token can read the database secret.

**One-time setup (you do this; the repository cannot).** Do not paste tokens into chat, an Issue or a script.

1. In Bitwarden Secrets Manager, create a project for the gateway and note its id.
2. Create a machine account for the gateway and give it **Can read, write** on that project only. Create an access token for it, and save it in your password manager (Bitwarden shows it once).
3. Give the existing host machine account **Can read, write** on the gateway project too, so host tools can still read the document key and refresh connection tokens.
4. Move each secret in the table above into the gateway project: edit the secret and change its project. Editing keeps the secret's id, so no setting changes. If you create a new secret instead, update the id in User Secrets. Move the existing per-connection secrets as well (names such as `Plaid:Item:<item id>` and `HealthConnection:RefreshToken:<id>`); step 7 lists any you missed.
5. Point both project settings at the gateway project:

   ```powershell
   dotnet user-secrets set 'GuardianEye:Plaid:TokenProjectId' '<gateway project id>' --project GuardianEye.Gateway
   dotnet user-secrets set 'GuardianEye:HealthSystems:TokenProjectId' '<gateway project id>' --project GuardianEye.Gateway
   ```

6. In an elevated PowerShell as the installing user, install with the gateway's token. The installer refuses to continue without it and refuses a token equal to `BWS_ACCESS_TOKEN`:

   ```powershell
   $gatewayToken = Read-Host 'Gateway machine-account token' -AsSecureString
   .\scripts\install-gateway-service.ps1 -SkipPublish -GatewayBwsAccessToken $gatewayToken
   ```

   (`GUARDIANEYE_GATEWAY_BWS_ACCESS_TOKEN` in the elevated session works instead of the parameter, and `republish-all.ps1` accepts the same parameter.) `-UseHostBwsToken` keeps the old behaviour of copying the host token into the settings file; it is a transitional escape hatch that warns on every run.
7. Verify. This prints pass or fail per check and never a token or a secret value:

   ```powershell
   .\scripts\verify-gateway-secrets-access.ps1 -IncludeConnectionSecrets -CheckWrite -OutsideProjectId '<host project id>'
   ```

   It checks that the gateway token differs from the host token, sees exactly one project, reads every secret the gateway is configured with (and, with `-IncludeConnectionSecrets`, every per-connection secret the database refers to, asking for the `postgres` password for one read-only query), finds each in the gateway project, is refused the database connection secret, and (with `-CheckWrite`) can create and delete a throwaway secret in the gateway project but not in the host project. Exit code 0 means all passed. Set `BWS_ACCESS_TOKEN` first if you can: the check then confirms the "outside" secret exists, so a refusal means something.
8. Confirm the broad token is not in the settings file (prints only True or False; the second must be False):

   ```powershell
   $raw = Get-Content "$env:ProgramData\GuardianEye\gateway.settings.json" -Raw
   $raw.Contains('"BwsAccessToken"'); $raw.Contains($env:BWS_ACCESS_TOKEN)
   ```

9. From chat, link a bank and connect a health record, and confirm both still work.
10. Issue #146's own check: in Secrets Manager remove the **host** account's access to the gateway project, confirm steps 7 and 9 still pass (the gateway no longer depends on the broad credential), then restore the host account's access.

**Rotating.**

- *Gateway token (routinely, or after any exposure of the settings file).* Create a new access token on the gateway machine account, run `install-gateway-service.ps1 -SkipPublish -GatewayBwsAccessToken <new>`, run the verification, then revoke the old token in Secrets Manager. A machine account can hold more than one token, so there is no gap.
- *Host token.* Create a new token on the host machine account, replace it in your password manager and in every session or saved copy that holds it, then revoke the old one. The gateway is unaffected. Run the verification afterwards; its first check also confirms the gateway token is still not the host token.
- *Suspected gateway compromise.* Revoke the gateway token first, then rotate what it could read: regenerate the Plaid and health portal client secrets in their dashboards and update the secrets, and expect people to reconnect banks and health records (refresh and access tokens are in the same project). This repository documents no rotation procedure for the document encryption key; do not replace that secret's value without recovering the data first ([document encryption](document-encryption.md)).
- *Suspected host compromise.* Revoke the host token and treat every secret in both projects as exposed, including the database connection secret.

**Keeping the broad token out of the user environment.** The service never reads your user environment, so the gateway no longer needs `BWS_ACCESS_TOKEN` to exist anywhere on the host. Your own tools still do. For script-driven work you can keep the host token in a Windows DPAPI-protected file instead of every program you start:

```powershell
. .\scripts\host-bws-token.ps1
Save-HostBwsToken -Token (Read-Host 'Host token' -AsSecureString)
Remove-UserBwsTokenEnvironment   # only removes the user variable after the file exists; programs already running keep their copy
```

The installer, `republish-all.ps1` and the verification script load the saved token for their own process when the variable is unset. This is a limited gain, not a cure: another program running as you can decrypt the file just as it could read the variable. Do **not** remove the user variable while you rely on programs that are started by something other than these scripts and read it from their environment: the local Lenses started by Claude Code or Claude Desktop, `sync-health-connections.ps1`, `setup-pets-database.ps1` and `add-household-member.ps1`. They stop working without it. Keep it there until each of those has its own way to get the token.

## 4. Backups

What happens each night at 03:00 (scheduled task `GuardianEye backup`, runs under its configured Windows account while signed in; a missed run starts when the host is next on):

1. `pg_dump` of the whole database, checked by reading it back with `pg_restore --list`.
2. The last 14 dumps are kept in `<LocalBackupDir>`.
3. The dump and the documents folder are copied to Google Drive through rclone's encryption layer, so Google only holds ciphertext. It uses `copy`, never `sync`, so a deletion here cannot erase the off-site copy.
4. Off-site dumps older than 30 days are pruned.

Check it worked: open `<LogDir>\guardianeye-backup.log`. A good night ends with `Off-site OK`. A line starting `FAILED:` says why. Common causes: rclone token expired, PC was off, Google Drive full.

One-time rclone setup: `winget install Rclone.Rclone`, then `rclone config` to make a `drive` remote named `gdrive` (scope `drive.file`, using a client ID managed by the household owner) and a `crypt` remote named `gdrive-crypt` pointing at `gdrive:<backup-folder>`. Save the crypt password and salt in Bitwarden.

Restore test: run `.\scripts\restore-test.ps1`, enter the `postgres` password, and look for `RESTORE TEST PASSED`. It uses a scratch database and drops it afterwards.

Google Drive is the current off-site backup destination. Check available capacity before including large media files; see the media proposal.

For application-level protection of retained source files, see [document store encryption](document-encryption.md).

To check an installation without changing it, ask an assistant connected with Gateway write access
to call `verify_guardianeye_setup`. The report covers the database connection setting, migration
history, document folder, component versions, configured Gateway login links, and grant references. Republish or reinstall the Gateway to apply migration-history read grants to the service role. On the host,
run `dotnet run --project GuardianEye.Gateway -- --verify-setup` to diagnose a Gateway that cannot start.
Use the same configuration as the Gateway and keep the report in the household's operations notes.

### Cleaning up leftover test data

Database tests that ran before the scratch-database guard left machine-named test pets (`Portal-1a2b3c4d`, `Rls-...`, `Synthetic Pet ...`) and test providers (`Epic-1a2b3c4d`, `Provider-...`, `Synthetic ...`) in the real database. Remove them with `scripts\cleanup-test-data.ps1`.

The default run is a dry run: it makes the removals inside a transaction that is rolled back and prints how many records it would remove and which it would keep, with the reason. Anything still referenced (for example by an append-only audit record or by health records) is kept, and no audit protection is turned off. Real pets and providers never match the name patterns. When the dry run looks right, run `.\scripts\backup-guardianeye.ps1 -SkipUpload`, then `.\scripts\cleanup-test-data.ps1 -Apply`. Applying refuses to run without a dump from the last 24 hours and asks you to type the database name before it commits. The script asks for the PostgreSQL admin password itself.

## 5. People and sign-in

Two checks must both allow a person: Auth0 (the Action) and the gateway (its own list).

**Add a person**

1. Have the member open the connector and sign in once. Auth0 must create their user before onboarding; the sign-in will be refused until the allow-list is updated.
2. In an elevated PowerShell session, as the same Windows user whose Gateway User Secrets are configured, set `AUTH0_MANAGEMENT_TOKEN` to a short-lived Auth0 Management API token with `read:actions`, `update:actions` and `deploy:actions`. Keep `BWS_ACCESS_TOKEN` available for the Gateway installer. Do not save either token in the repository or paste it into chat.
3. Run the single onboarding command from the repository root, using the exact issuer-qualified Auth0 subject (for Google, the suffix looks like `google-oauth2|<user-id>`):

   ```powershell
   .\scripts\add-household-member.ps1 -Name "<display name>" -Subject "https://<auth0-tenant>.auth0.com/|google-oauth2|<user-id>" -Access read
   ```

The command creates or reuses the Health Lens person and login link, reuses the matching `Gateway:Users:N` slot or selects the first free index, updates the Gateway User Secrets, rebuilds and deploys the Auth0 Action `ALLOWED_USERS` secret from the Gateway subject list, then runs `install-gateway-service.ps1 -SkipPublish`. Re-running it with the same subject and name is safe. Use `-Access write` only when the member needs write access to Gateway tools. `-DryRun` validates the Gateway settings and previews the planned changes without changing Auth0, User Secrets, the database or service.

If a later step fails, the error identifies which parts already completed and gives the recovery command. The Health Lens person and account link can safely be retried. After onboarding, have the member sign in again and confirm they can reach only the intended household data; without the Health Lens account link, they cannot see health records.

**Remove a person**: delete their ID from the Action secret (redeploy) and from User Secrets, then re-run the installer. Their person record and any records stay; to stop access, delete their `core.person_account` row (and revoke shares).

**Health access rules** (ADR-0017, the short version): a person sees their own records, a child's records if they are the child's guardian, and records another person has shared with them. A child never sees a parent's records unless the parent shares them. Sharing is revocable at any time by the person it protects, their guardian, or the person it was shared with. Sensitive records (mental health and similar) are excluded from a share unless it says so. Every look at someone else's records is logged, and each person can ask for the log.

- Rename a person: `dotnet run --project GuardianEye.Lens.Health -- --rename-person "Old name" --to "New name"`. Everything is keyed by the person's id, so records, sign-in links, shares and health connections follow. Restart the lens (reconnect with /mcp) so running copies pick up the name.
- Add a child: `dotnet run --project GuardianEye.Lens.Health -- --add-person "Child"`, then `--add-guardian "Parent" --child "Child"` for each guardian.
- Share records: ask the local Claude Code (Health Lens connected) to share records with an authorized household member, using the required record category. Sharing is local only on purpose, so a phone assistant cannot widen access.
- See and revoke shares: `list_health_shares` and `revoke_health_share`, which also work from the phone.
- Who has looked at my records: `get_health_access_log`.

**Health import:** put the file in `<DocumentRoot>\Pending`, then ask the local Claude Code to import it for the right person and provider (register a provider first with `add_health_provider`; mark psychiatry practices `sensitive`). A FHIR bundle (`.json`) becomes records; PDFs and XML are kept as documents. Rows are never overwritten: a changed record becomes a new version.

**Health providers:** `list_health_providers` pages its results (default 50, at most 200) and takes `nameContains`, `kind` and `connectedOnly`. Machine-made test entries (a `test` kind, or a generated name with no kind) are hidden unless `includeTestEntries` is true, and `hiddenTestEntries` says how many were left out. Give every real provider a kind with `add_health_provider`. `start_health_connection` and `import_health_file` accept a provider's exact name or its id; a near miss is never guessed, and the error lists close names to confirm. To clean up leftovers, list them with `includeTestEntries`, then run the local-only `merge_health_providers` (moves records, sync history and connections into the provider to keep, and carries reminders with their due dates, opt-in and completion state, and the sources of imported facts, so the next sync updates them instead of conflicting; it refuses when a moved reminder would overwrite an existing one) or `delete_health_provider` (only when nothing refers to it). Both report what they would do until called with `confirm=true`.

**Vet clinic portal addresses:** save each clinic once with `add_pet_clinic` (its name and the https portal link; a Shepherd portal link looks like `https://petportal.vet/<clinic-name>`). Then "sync my vet records" starts from `list_pet_clinics` and opens that address for you to sign in. Only the link is stored, never a login, and the tools run only on the host (`update_pet_clinic` changes a name, address or portal kind).

**Shepherd Pet Portal import:** the owner's portal session is the source. The Shepherd Open API requires a clinic-issued API key and clinic participation, so the owner import does not call it. Have the owner sign in themself in a browser; never handle their password or email verification code. Use only records visible there, summarize the visits, weights, and vaccinations to import, and get confirmation before calling the local-only `import_pet_portal_records` tool. The tool validates the selected pet's records, stores a private JSON snapshot under the document root's `pets` folder, and links imported claims to it. It is not exposed by the remote Gateway. Portal users may see vaccine history and line-item service history without complete SOAP notes or lab results; request missing records from the clinic. Before routine use, verify that records visible in the authorized portal match the import summary.

**Pet PDF extraction:** put a clinic record PDF (one pet per PDF) in the Pending folder and call the local-only `extract_pet_pdf_records` with the pet and file name. It reads the PDF text, keeps the original in the private document store and stages one candidate per line under the headings Vaccinations, Weights, Visits, Medications and Conditions, each beside its page and source line. Nothing becomes a pet record until the user approves a candidate with `approve_pet_extraction_candidate`; a value flagged missing, ambiguous or malformed (for example `03/04/2026`) must be supplied in the corrections, and a value that disagrees with the document or a saved record needs `confirmFlags=true`. `reject_pet_extraction_candidate` saves nothing and is final. `list_pet_extraction_candidates` shows pending candidates, or with `recordId` the PDF, page and line a saved record came from. A scanned or photographed record has no text to read and is refused; enter it with the `record_*` tools. The tools are not exposed by the remote Gateway. After a Gateway republish the migration `AddPetExtractionCandidates` creates `pets.extraction_candidate`. Verify with a synthetic PDF, never a real record, in a test household.

**Running the tests:** `.\scripts\create-test-database.ps1 -Run` creates a scratch database (once) and runs the access and import tests against it. The tests never touch the real database.

**Auth0 settings that matter** (they are easy to break):

- API identifier must equal the gateway's public MCP URL: `https://<host-label>.<tailnet-domain>.ts.net/mcp`. A mismatch gives "Service not found".
- Enable Resource Parameter Compatibility Profile and Dynamic Client Registration. Configure the API's user-access policy to authorize the intended applications, and allow offline access when required. A missing setting gives "Client is not authorized to access resource server".
- Make the Google connection available to the intended users at the domain level.
- Attach the Action to the post-login flow and test both allowed and refused sign-ins.
- Remove an unused API only after confirming no active clients depend on it.

### Prevent Claude connector retries from filling the application limit

Claude's `Register automatically` option uses Auth0 Dynamic Client Registration (DCR). A new authorization attempt can create another Auth0 application, and Auth0's Free tenant limit is 10 applications. Use Claude's stable published client identity (CIMD) for this connector instead:

1. In Auth0, open **Settings → Advanced** and enable **Client ID Metadata Document Registration**, then **Dynamic CIMD Registration**. Auth0 introduced dynamic CIMD registration as an Early Access feature in October 2026; review the current Early Access terms before enabling it. Keep the existing Dynamic Client Registration setting enabled for clients that still need DCR.
2. In Claude, remove the existing GuardianEye custom connector and add it again with the same public `/mcp` URL. Under **OAuth client**, select **Use Claude's published identity** (not **Register automatically**). If this option is unavailable in the installed Claude version, use the documented DCR configuration. Complete sign-in for each intended household account.
3. Verify an authorized account can sign in and make a read-only request. Retry sign-in once and confirm the Auth0 application list does not gain another Claude client. Auth0 CIMD requires a working HTTPS metadata URL and redirect URI match. If the tenant uses a post-login Action, check for active legacy Rules, which can prevent CIMD sign-ins.
4. After successful verification, identify the old duplicate Claude DCR applications by client ID and delete only those known duplicates in **Applications → Applications**. Preserve GuardianEye's regular applications and any client still in use. Deleting the old records frees the existing slots; switching the connector alone does not remove them.

**Check and clean up with a script.** `scripts\auth0-claude-clients.ps1 -Domain <tenant domain>` reports whether the tenant advertises CIMD and Dynamic Client Registration (no credential needed). With a Management API credential (see `Get-Help scripts\auth0-claude-clients.ps1`) it also shows how many of the tenant's application slots are used and which applications are Claude registrations (named `Claude`, not first-party). Nothing is deleted unless `-Prune <client id>[,<client id>]` is passed; each id must be in that Claude list, each delete asks for confirmation, and `-WhatIf` previews. Auth0 does not say which device a registration belongs to, so a deleted one means that device removes and re-adds its connector.

If CIMD is unavailable or the sign-in check fails, restore the connector using **Register automatically** and the existing DCR setting. Do not delete an Auth0 application unless its client ID has been confirmed to be an obsolete Claude DCR registration.

References: [Claude connector OAuth client options](https://support.claude.com/en/articles/11176164-use-connectors-to-extend-claude-s-capabilities) and [Auth0's CIMD setup and limitations](https://auth0.com/blog/registering-mcp-clients-with-cimd-in-auth0/).

## 6. Common jobs

**After a new migration (new tables):** apply it (`dotnet run --project GuardianEye.Gateway -- --migrate` applies core, pets, health and finance; the Pets and Health Lenses have their own `--migrate` for their schemas), then run `install-gateway-service.ps1 -SkipPublish` (elevated) so the gateway's database role gets its permissions on the new tables.

**After changing gateway code:** run `install-gateway-service.ps1` (elevated). It publishes and restarts the service.

**After changing Pets Lens code (Claude Code on the host):** stop the Lens (`Stop-Process` on the `dotnet` process running `GuardianEye.Lens.Pets.dll`), run `publish-pets-lens.ps1`, then reconnect in Claude Code with `/mcp`. Publishing fails while a client holds the DLL.

### Opt in to a health system

Ask the health system or its portal vendor for the patient-facing SMART on FHIR R4 endpoint and registration instructions. A portal login alone does not grant API access. Register an OAuth client for the tenant and register the exact HTTPS callback, for example https://gateway.example.invalid/health-systems/callback. The gateway supports public SMART clients using PKCE and confidential clients. Keep tenant URLs, provider names and registration details in private host configuration.

In PowerShell on the host, set Gateway User Secrets. Use the provider's name to choose a stable lowercase slug, such as example-clinic. Add one definition per tenant you want to expose.

~~~powershell
$system = 'GuardianEye:HealthSystems:Systems:example-clinic'
dotnet user-secrets set 'GuardianEye:HealthSystems:RedirectUri' 'https://gateway.example.invalid/health-systems/callback' --project GuardianEye.Gateway
dotnet user-secrets set 'GuardianEye:HealthSystems:TokenProjectId' '<BWS refresh-token project ID>' --project GuardianEye.Gateway
dotnet user-secrets set "$($system):Name" 'Example Clinic' --project GuardianEye.Gateway
dotnet user-secrets set "$($system):FhirBase" 'https://fhir.example.invalid/r4' --project GuardianEye.Gateway
dotnet user-secrets set "$($system):ClientId" '<registered OAuth client ID>' --project GuardianEye.Gateway
~~~

- **Public client.** Set `PublicClient` to true under the same slug. This registration needs no client secret.
- **Confidential client.** Store the actual client secret in Bitwarden Secrets Manager. Set `ClientSecretId` under the slug to the Bitwarden item's ID. Leave `PublicClient` unset or set it to false.
- **Split authorization host.** If the tenant's verified SMART metadata uses a different host for authorization or token exchange, set `TrustedAuthorizationHost` to that hostname under the slug.
- **Shared registration.** Systems may inherit a shared `GuardianEye:HealthSystems:ClientId`, or use a `ClientIdSecretId` reference where a deployment already stores its client ID in Bitwarden. Prefer per-system client secret references so each confidential tenant uses the intended registration.

Keep the client secrets and the refresh-token project in the gateway project, and give the gateway's own machine account (not the host's) read access to the client secrets and write access to the refresh-token project ([Gateway secrets access](#gateway-secrets-access)). Make `bws.exe` available on machine PATH and pass the gateway's token to the installer with `-GatewayBwsAccessToken`. Run `scripts/install-gateway-service.ps1` with `-SkipPublish` for a settings-only update to an already upgraded gateway. For a new release with migrations, use the full release procedure above. The installer copies settings to the restricted service configuration.

After installing, reconnect the MCP client to refresh its tool list. Ask it to run `list_connectable_health_systems` and confirm the name and slug appear. The Health Lens provider must already exist (`add_health_provider` is local only). Ask to connect the health record. The assistant calls `start_health_connection` with the configured slug and the provider, and the patient or authorized guardian opens the one-use sign-in link within about 10 minutes. Check `list_health_providers` or `--health-status` afterward. For a failed callback, check the gateway log.

Only systems defined by the host operator appear in MCP. A user opts in to a configured system by authorizing their own portal sign-in. The assistant cannot add system definitions or supply destinations. Leaving the systems section empty disables chat-based connections and needs no portal credentials.

### Upgrade existing gateway and Health Lens settings

1. Back up the private User Secrets and database through your normal protected backup process. Run `pwsh -File scripts/convert-health-system-secrets.ps1` as the account that owns the User Secrets. It converts both projects when present, asks for missing display names and confirms provider-based slugs. It updates the old gateway callback path in saved settings. If a deployment supplies these settings through another configuration source, move those keys manually and remove the old ones.
2. Register the new `/health-systems/callback` URI for each applicable OAuth app before deploying. Disable the old **GuardianEye Epic sync** scheduled task before upgrading. The new gateway and MCP clients use only the new route and tool name.
3. Run a full release so the database migration renames the connection table in place. Publish the Health Lens and register the **GuardianEye Health Sync** task using `scripts/sync-health-connections.ps1 -Register`. If the task runs under a different account, convert that account's Health Lens User Secrets and make sure it can read the existing refresh-token project. Once the new task works, remove the disabled old task.
4. Check discovery and fresh sign-in from MCP, then verify that an existing connection still refreshes. Existing rows and refresh-token references are preserved. Changing a slug does not require reconnecting. Removing a definition disables new sign-ins for that system, while a saved connection can still refresh with its saved settings and credentials.


**Healow system settings:** In the gateway's private per-system settings, set `Name` to the practice name, `FhirBase` to that tenant's HTTPS FHIR R4 base, `ClientId` to the registered public client ID, and `PublicClient=true`. If SMART metadata uses an authorization host separate from the FHIR host, set `TrustedAuthorizationHost` to the verified host. Do not configure a client secret for a public PKCE client. Keep the selected practice name, tenant endpoint, organization identifier, and app registration details in private configuration. Verify connection and record import only through an authorized patient sign-in in the private deployment.

**Linking a bank (Plaid), from chat:** ask the assistant, for example "link my bank". It calls `start_plaid_link` and returns a link to the gateway's own page (`<PublicUrl>/plaid/link?state=...`). Open it on any device, sign in to the bank in Plaid's window, and the page says it is linked. Only the person themself, or a guardian of a child, can link; the link works once and expires in about 10 minutes. The accounts and transactions are then readable with `list_finance_accounts`, `get_account_balances` and `get_transactions`, visible to the owner, an active guardian, and anyone granted the `finance` domain (the same `core.access_grant` rules as health). `list_plaid_connections` shows each bank's status; a bank marked needs-reconnect is re-signed-in with `start_plaid_link` passing its item id as `reconnectItemId`. New transactions arrive when Plaid sends a `SYNC_UPDATES_AVAILABLE` webhook to `<PublicUrl>/plaid/webhook` (accepted only with a valid signed `Plaid-Verification` header); `sync_finance_item` pulls on demand. A background pass in the gateway (every 15 minutes) is the safety net: it syncs any active bank whose last sync failed, that has never synced, or that has not synced for 24 hours, backing off to at most 6 hours between attempts for one that keeps failing. So a missed or failed webhook heals itself; `list_plaid_connections` shows the last error while it is failing. Replaying a sync is safe: a changed transaction keeps its old version and a removed one is kept as history.

*One-time setup:* get Plaid Production access. Put the public client ID directly in Gateway User Secrets as `GuardianEye:Plaid:ClientId`; create only the confidential secret in Bitwarden Secrets Manager as `Plaid:ClientSecret:Prod`. Set `GuardianEye:Plaid:ClientSecretSecretId` to that BWS item ID and `GuardianEye:Plaid:TokenProjectId` to the project where new access-token secrets are created. Production is the default; set `GuardianEye:Plaid:Environment` to `Sandbox` only when intentionally using test data, and configure the matching Sandbox client ID and client-secret ID. Put the client secret and the token project in the gateway project ([Gateway secrets access](#gateway-secrets-access)), make sure `bws.exe` is on the machine PATH, and run `install-gateway-service.ps1 -GatewayBwsAccessToken <the gateway's own token>` (or add `-SkipPublish`), which copies the configuration into `gateway.settings.json` with the gateway's machine-account token (never the host's). Create the `finance` tables first with `dotnet run --project GuardianEye.Gateway -- --migrate` (it finds the database the same way the Lenses do, through `GuardianEye__Database__ConnectionStringSecretId`, and needs `BWS_ACCESS_TOKEN`; it also brings core, pets and health up to date, and is safe to repeat): the installer grants the gateway's database role on the `finance` schema and fails if it does not exist yet. No webhook address needs registering in the Plaid dashboard, because each link request carries it. A bank linked in Sandbox has a Sandbox access token and must be linked again after switching the gateway to Production. In Sandbox use Plaid's test institution and credentials from Plaid's docs; Sandbox data is made up. If the page says linking did not finish, read `<LogDir>\guardianeye-gateway.log`. After deployment with Production credentials, complete one authorized live bank link and confirm that account and transaction data sync.

**Importing a credit report (Finance Lens), from chat:** get the report yourself from [AnnualCreditReport.com](https://www.annualcreditreport.com/) (checking your own report is a soft inquiry) and download one bureau's text-based PDF. Then ask the assistant to import it. It calls `start_credit_report_import` and returns a link to the gateway's own page (`<PublicUrl>/finance/credit-report/import#state=...`). Only the person themself, or an active guardian, can start an import. Open the link on any device and choose the PDF. The link expires in about 15 minutes and is used up when a PDF is accepted for review; a rejected file leaves it usable, so reopen the same link to try another file. GuardianEye never asks for bureau credentials. The upload page checks the PDF signature, 25 MB, 100 pages, 2,000,000 characters of selectable text and a recognisable Equifax, Experian or TransUnion report; scanned or image-only, encrypted and malformed PDFs are rejected with the cause and next step. The review page shows the extracted text of every page (editable), a best-effort grouping into sections and source label/value pairs, and the detected bureau and as-of date. Full SSNs, dates of birth and account identifiers are redacted or masked before anything is shown, and again after any edit. Nothing is saved until the person confirms; the review draft also expires in about 15 minutes. The PDF is processed in memory and never stored. Confirming saves one row in `finance.credit_report`: bureau, as-of date, import time, page count, the reviewed page text, its derived sections and a content hash. Confirming identical reviewed content again saves nothing new; changed content is kept as a separate snapshot.

Snapshots are read with `list_credit_reports`, `get_credit_report_data` (one page at a time) and `search_credit_report_data`, by the person, an active guardian, or a finance share that explicitly includes sensitive data. They are bureau-reported data as of the report date, not current servicer balances, and the section grouping is heuristic, so the page text is authoritative. When the newest report's as-of date is at least 90 days old (the upload date does not count), `list_credit_reports`, `list_finance_accounts`, `get_account_balances` and `get_transactions` carry a reminder to obtain and upload a fresh report. GuardianEye cannot fetch one for you. `delete_credit_report` removes a snapshot, its text and any derived liability observations; only the person or an active guardian can use it. The change log records only the bureau, as-of date and page count, never report text.

*One-time setup for credit-report import.* Set `Gateway:PublicUrl` to the gateway's https address, as for Plaid linking. If it is unset the link falls back to `http://127.0.0.1:5180`, which only works in a browser on the host PC. On an existing host, after deploying the new build run `dotnet run --project GuardianEye.Gateway -- --migrate` to create `finance.credit_report`, then run `install-gateway-service.ps1` again. The installer revokes and re-grants the gateway role's table privileges on every run, so until it is re-run the role has no access to the new table (`DELETE` is granted explicitly, table by table). Because `list_finance_accounts`, `get_account_balances` and `get_transactions` also read it for the reminder, skipping either step breaks those existing tools as well as the new ones, with a missing-table or permission error. Verify with a synthetic report: upload, review, confirm, read it back through the tools, then delete it.

Ask the assistant to list debts or show a liability’s history after confirming a report. Each observation has the bureau, as-of date, age and import time. Compare the result with the reviewed report if the text layout yields partial values. If an account has an uncertain match, the person or an active guardian can choose one of the displayed candidates or confirm a separate account. Deploy the Finance migration and rerun the Gateway installer before using these tools so the database role can read the new tables and remove liabilities whose last report was deleted.

**Connecting a health record locally (Epic, `--health-connect`):** publish the Health Lens, then run `dotnet GuardianEye.Lens.Health.dll --health-connect --health-base <the system's FHIR R4 address> --person "Name" --provider "Name"` and sign in on the health system's page. This saves a refresh token and imports the record. `--health-sync-all` then refreshes every connection with no sign-in; `scripts\sync-health-connections.ps1 -Register` schedules it daily at 06:00. `--health-status` lists each connection's last sync and which need a new sign-in. Epic retires a refresh token each time it is used, and the health system sets how long an unused sign-in lasts, so a connection that cannot refresh is marked needs-reconnect and skipped until the user reconnects. The sandbox cannot be connected: it holds made-up patients. Epic issues a client secret per health system and environment (generated in the app's Manage Keys dialog when the system is activated). Save each in Secrets Manager and pass the production one's ID as `--health-secret-id <id>` when connecting; it is stored on the connection and used by `--health-sync-all`. Provide the matching per-system secret ID for each confidential client. Epic production apps need an https redirect: register `<PublicUrl>/health-systems/callback` and set `GuardianEye:HealthSystems:RedirectUri` to that same address in the Health Lens user secrets. The gateway hands a `state` it did not issue on to the local sign-in on port 8765, so this path keeps working when the browser session and Health Lens use the same host.

**Phones and AI clients cache the tool list.** After a tool is added or renamed, start a new chat or toggle the connector.

**Reboot:** the gateway and Postgres should start automatically. After a restart, check `Get-Service GuardianEyeGateway` and open `https://<host-label>.<tailnet-domain>.ts.net/healthz`. It should return `{"status":"ok"}`.

### Store and read Bills Lens history

The local Bills Lens uses the shared database connection from the host quickstart. Run
`dotnet run --project GuardianEye.Lens.Bills -- --migrate` once with the database owner connection
to create the `bills` schema. Run it again after a Bills schema update. The normal database dump includes this schema.

`get_all_bills` refreshes the configured sources and stores distinct successful observations. A failed refresh
returns the previous observation for that provider when available. `IsCached` and `FetchedAt` identify stored
values and their age. Use `list_bill_history` to read previous observations without contacting providers.

### Share a pet care summary

Apply Gateway migrations and rerun the service installer so the gateway database role can access the new share table. Set `Gateway:PetCareShareOwner` in Gateway User Secrets to the exact issuer-qualified login of the linked, write-enabled owner. Reinstall the service with the updated settings and reconnect as that owner.

Ask the connected assistant to create a pet care share for the pets named in `list_pets`. Confirm the exact pets and a lifetime of one to 168 hours. Send the returned link privately to the caregiver and keep its separate share ID. Ask the assistant to revoke that ID if access should end early. Verify deployment using synthetic pets and a recipient browser without a GuardianEye login.

### Check a FamilyMobile bill

1. Open FamilyMobile's official website or app and sign in yourself. Complete any verification there.
2. Open the current bill or payment summary. Check the amount due, due date, and billing period. If the portal shows a recent payment or an autopay date, compare it with the current bill before recording anything.
3. If you want a reminder or a history, record the provider, amount, due date, billing period, and date checked in your private budget or calendar. Leave a field blank when the portal does not show it. Keep phone numbers, account identifiers, passwords, and verification codes out of notes shared with an assistant.

The sign-in challenge makes FamilyMobile a manual source. A FamilyMobile error or missing entry in `get_all_bills` leaves its balance unknown. Check the portal for the current balance.

## 7. When something breaks

Which version is running: every build is stamped with its git version. Ask the assistant "what version of GuardianEye is running?" (it calls `get_guardianeye_version`), or read the `GuardianEye starting:` line at the top of the gateway log. A value like `vYYYY.MM.DD` is that release exactly; `vYYYY.MM.DD-3-g<sha>` is 3 changes after it; `-dirty` means it was published with uncommitted changes. Include the value in bug reports. Compare the running version with the expected release after publishing.

| Symptom | Check |
|---|---|
| Phone AI says the connection is not responding | `Get-Service GuardianEyeGateway`, then `/healthz` locally (`http://127.0.0.1:5180/healthz`) and publicly. Local good and public bad means Funnel: `tailscale funnel status` |
| Tailscale CLI says `unexpected state: NoState` | First confirm the local gateway is healthy at `http://127.0.0.1:5180/healthz`. Then check `Get-Service Tailscale` and `Get-Process tailscale-ipn -ErrorAction SilentlyContinue`. If the Tailscale service is running but the process check returns nothing, launch the Windows UI client with `Start-Process "$env:ProgramFiles\Tailscale\tailscale-ipn.exe"`, wait about 20 seconds, then run `tailscale status` and `tailscale funnel status` again. |
| Funnel not serving | After Tailscale is in the `Running` state, check `tailscale funnel status`. If Funnel is actually disabled, run `tailscale funnel --bg 5180`; Funnel must be enabled for the tailnet. |
| Signed in but the tools fail with 403 | The person is missing from `Gateway:Users` in User Secrets, or the installer was not re-run |
| "access_denied" at the sign-in page | Their ID is not in the Action's `ALLOWED_USERS` (or the Action is broken) |
| Gateway will not start | `<LogDir>\guardianeye-gateway.log`. Usual causes: bad settings file, Postgres not running, port in use |
| Gateway cannot reach the database | `Get-Service postgresql-x64-17`; role permissions after a migration (section 6) |
| AI client does not use the pet tools unless told to | New chat or toggle the connector. The server sends instructions telling clients to use these tools for any pet question; clients vary |
| Backup log shows FAILED | Read the message. Token expired: `rclone config reconnect gdrive:`. rclone missing: `winget install Rclone.Rclone` |

Audit trail: every create, update, import and delete is in `pets.change_log` with before and after values, who did it and where from. It is append-only: the database refuses updates and deletes on it. The gateway log also records each remote tool call and who made it, without the arguments.

### Monitor the Windows host

Run `scripts/check-host-health.ps1` as the account that runs the local Lenses. Provide every distinct local volume that holds the database, documents, logs or backups by passing one existing directory per volume. Pass the published Pets and Health DLL paths for the Lenses you use. Supply the public HTTPS health URL to check Funnel reachability from the Windows host.

```powershell
.\scripts\check-host-health.ps1 -StoragePath C:\GuardianEye\documents,D:\GuardianEye\backups `
  -MinimumFreeGiB 10 -PetsLensDll C:\GuardianEye\pets\GuardianEye.Lens.Pets.dll `
  -HealthLensDll C:\GuardianEye\health\GuardianEye.Lens.Health.dll `
  -PublicHealthUrl 'https://example.invalid/healthz'
```

Replace the example paths and public address. Set `-PgIsReady` and `-PostgresPort` if PostgreSQL uses a different installation or port. The Lens checks use each installed Lens's DB configuration and require the same Bitwarden access as the corresponding local Lens. They check migrations without applying them. The local Gateway health endpoint checks the running process. Pair this with a periodic authorized read-only MCP check for any in-process Lens you use.

When a Gateway request fails without an HTTP response, read `%LOCALAPPDATA%\GuardianEye\Logs\host-health.log` under the monitor account for details such as DNS, TLS, or timeout errors. Use `-DiagnosticLogPath` to put the log in a different private location writable by that account. Keep its contents private. The output and Application event refer to the log without including the underlying exception.

For unattended checks, register the Application event source once in elevated Windows PowerShell using `New-EventLog -LogName Application -Source GuardianEyeHealth`. In Task Scheduler, run the script with Windows PowerShell and the verified arguments plus `-EventLog`, every five minutes. Use the Lens account and choose **Do not start a new instance** if a check is already running. Failures exit with code 1 and produce Application event **4601** under source **GuardianEyeHealth**. Set up your event-log monitor to notify on that source and ID. Verify one failure in a staging run by passing an unrealistically high free-space threshold, then repeat with the real threshold and check for exit code 0.

Also configure an independent HTTPS monitor to check the public `/healthz` from outside the household and notify the operator on repeated failures. It should expect HTTP 200 with a JSON `status` of `ok`. The outside monitor covers outages that prevent Windows from running tasks or sending events.

## 8. Host replacement recovery

Follow the [disaster recovery runbook](disaster-recovery.md) after host loss or a Windows reinstall. For a planned move, see the [mini-PC migration runbook](mini-pc-migration.md).

## 9. Open items

- Reboot test of the service and Funnel.
- Test the Auth0 Action with both allowed and refused accounts.
- Enable full-disk encryption (BitLocker or device encryption) on the host.
- Configure health checks and alerting (ADR-0013), consider a UPS, and review host sleep settings.
