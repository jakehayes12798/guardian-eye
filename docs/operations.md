# GuardianEye operations guide

Draft: written from what was built and tested on 2026-12-05. Anything marked "untested" has not been exercised yet. Read this first when something breaks.

## 1. What is running, and where

| Piece | What it does | Where it lives |
|---|---|---|
| PostgreSQL 17 | Holds all records (schemas `core`, `pets`, `health`) | Windows service `postgresql-x64-17`, port 5432 (local only) |
| Gateway | The remote entry point; checks the sign-in token, then runs the Pets and Health tools | Windows service `GuardianEyeGateway`, listens on `127.0.0.1:5180` |
| Tailscale Funnel | Publishes the gateway on the internet over HTTPS | `https://guardian-host.tailf2c9db.ts.net` forwards to `http://127.0.0.1:5180` |
| Auth0 | Signs people in (Google) and issues tokens | Tenant `dev-3whwo1hn1icqjdaa.us.auth0.com` |
| Pets Lens (local) | The same tools for Claude Code on this PC, no sign-in | Published to `C:\Dev\guardianeye\pets-lens` |
| Health Lens (local) | Health tools for Claude Code on this PC, including the local-only import and sharing tools | Published to `C:\Dev\guardianeye\health-lens` |
| Document store | Original PDFs, named by SHA-256 hash | `C:\Dev\guardianeye-documents` (`Pending`, `Processed`, `pets`, `health`) |
| Backups | Nightly dump plus encrypted off-site copy | `C:\Dev\backups` and Google Drive folder `guardianeye-backups` |

How a phone question flows: phone AI app, then Auth0 sign-in, then Funnel, then the gateway (checks the token and the allow-list), then the Pets tools, then PostgreSQL.

Useful paths:

- Gateway program: `C:\Dev\guardianeye\gateway`
- Gateway settings: `C:\ProgramData\GuardianEye\gateway.settings.json` (readable only by SYSTEM, Administrators and the service)
- Logs: `C:\Dev\logs` (`guardianeye-gateway.log`, `guardianeye-backup.log`)
- Repo: `C:\Users\jbhay\GitHub\guardian-eye`

Production gateway logs default to Information, with ASP.NET Core and EF database-command categories at Warning to keep imports readable. For temporary troubleshooting, set `GuardianEye:Logging:MinimumLevel` to `Debug` in the Gateway User Secrets and rerun `scripts/install-gateway-service.ps1 -SkipPublish`; remove the setting and rerun the installer when finished. The setting is copied into the protected service configuration file.

The installer and Lens publish scripts remove inherited folder grants from published programs. SYSTEM and Administrators retain full control. The gateway service can read and run its own program, read its settings and documents, write its logs, and (when chat-based Epic connections are configured) modify the document `Pending`, `Processed`, and `health` folders. The interactive account used to publish and run the Lenses can modify the Lens folders, documents, logs, and backups; it has read access to the Gateway program folder. The service has no backup access, and the interactive account has no access to the gateway's settings folder, which holds the service's secrets. The backup task tries to reapply the backup-folder and backup-log ACLs each run; if it cannot (for example a folder created by an elevated process), it logs a warning and still takes the backup. Permissions are set by `scripts/set-private-folder-acl.ps1`, which writes the allowed entries before removing inherited ones so a failure never leaves a folder locked; `scripts/test-private-folder-acl.ps1` checks it in a temporary folder (no elevation needed).

## 2. The scripts

### Host folder options

The gateway installer accepts `-InstallDir`, `-ConfigDir`, `-LogDir`, and
`-DocumentRoot`. Defaults remain `C:\Dev\guardianeye\gateway`,
`C:\ProgramData\GuardianEye`, `C:\Dev\logs`, and
`C:\Dev\guardianeye-documents`. For example:

```powershell
.\scripts\install-gateway-service.ps1 -InstallDir 'D:\GuardianEye\gateway' -ConfigDir 'D:\GuardianEye\service-settings' -LogDir 'D:\GuardianEye\logs' -DocumentRoot 'D:\GuardianEye\documents'
```

`republish-all.ps1` accepts the same gateway folders plus `-PetsLensDir` and
`-HealthLensDir`; defaults are the current `C:\Dev\guardianeye\pets-lens` and
`C:\Dev\guardianeye\health-lens`. A full release sends the selected log and
document folders to the migration process and installer. `backup-guardianeye.ps1`
accepts `-LocalDir`, `-DocumentRoot`, `-LogDir`, and `-PgBin`. When registering a
backup task, it saves the selected folder and PostgreSQL options in the task.
Individual Lens publish scripts already accept `-Output`. Pass a folder option only
when you want to change it: a passed `-DocumentRoot` overrides the
`GuardianEye:Documents:Root` User Secret, and one you leave out keeps using the
secret (or the default). The standalone Pets, Health and Bills Lens programs still
write their own logs to `C:\Dev\logs`; only the Gateway and backup log folder
is configurable today.

All are in `scripts/`. They work in Windows PowerShell 5.1 and PowerShell 7. Run from the repo folder.

| Script | When to use it | Needs |
|---|---|---|
| `setup-pets-database.ps1` | Once, on a new machine: creates the database and the `guardianeye` role, saves its connection string in Bitwarden Secrets Manager, applies migrations | The `postgres` password, a configured BWS machine account and CLI, and browser access to the GuardianEye Bitwarden project |
| `install-gateway-service.ps1` | After changing gateway code, after changing Gateway User Secrets, or after any new migration. Add `-SkipPublish` if only settings or grants changed. `-DryRun` previews. `-Uninstall` removes the service only | An elevated terminal, `BWS_ACCESS_TOKEN`, `bws` on PATH, the shared database secret ID in Pets or Gateway User Secrets, and the `postgres` password |
| `republish-all.ps1` | One-command release: asks for the `postgres` password first so the rest runs unattended, checks prerequisites and builds, stops the gateway and local Lenses, applies core/pets/health/finance migrations, publishes the Pets and Health Lenses, then publishes and restarts the gateway with refreshed database grants. A failed migration stops the release; inspect the database before restarting because some schemas may already have migrated. `-SkipGateway` or `-SkipLenses` does a partial republish without migrations. Bills Lens not covered | An elevated terminal and everything `install-gateway-service.ps1` needs; reconnect the Lenses with `/mcp` afterwards |
| `publish-pets-lens.ps1` | After changing Pets Lens code, so Claude Code gets the new tools | Stop the running Lens first (see section 6) |
| `publish-health-lens.ps1` | After changing Health Lens code; then `claude mcp add guardianeye-health -- dotnet C:/Dev/guardianeye/health-lens/GuardianEye.Lens.Health.dll` once | Stop the running Lens first |
| `create-test-database.ps1` | Once, to create the scratch database the tests use; `-Run` also runs the tests | The `postgres` password |
| `backup-guardianeye.ps1` | Runs nightly. Run by hand any time. `-SkipUpload` makes a local dump only. `-Register` creates the nightly task, `-Unregister` removes it | rclone configured (section 4) |
| `restore-test.ps1` | Monthly, and after big changes. Proves the newest off-site backup restores | The `postgres` password |
| `setup-bitwarden-secrets-manager.sh` | Only if Bitwarden Secrets Manager is adopted (ADR-0005) | Not in use today |

The full `republish-all.ps1` run interrupts the gateway and local Lenses while migrations and publishing finish. It uses the installer's database secret ID and rejects direct connection-string overrides, which could target a different database. Confirm a usable backup before a migration that changes or removes existing data. If a migration fails, leave the gateway stopped until the schema and recovery plan are checked; earlier schemas in the same run may already have migrated.

## 3. Secrets: where each one lives

| Secret | Where | If lost |
|---|---|---|
| Database connection used to provision the app roles | Bitwarden Secrets Manager secret `GuardianEye:Database:ConnectionString`; the secret's id (not a secret) is in the user-level environment variable `GuardianEye__Database__ConnectionStringSecretId`, which every Lens and the gateway read. The Gateway installer reads that shared connection to create its separate least-privilege `guardianeye_gateway` role, then stores that role's connection string in the protected Gateway settings file | Reset the source role in Postgres and update the BWS secret; re-run the Gateway installer if its provisioning access changed |
| Gateway settings (authority, audience, users) | User Secrets are the source of truth. The installer copies them into `C:\ProgramData\GuardianEye\gateway.settings.json` | Edit User Secrets, then re-run the installer |
| `postgres` superuser password | Your memory or Bitwarden. Never stored by these tools | Reset through PostgreSQL's documented procedure |
| rclone remotes `gdrive` and `gdrive-crypt` | `%APPDATA%\rclone\rclone.conf` | Re-run `rclone config`. You must enter the same crypt password and salt, which are saved in Bitwarden, or the backups cannot be read |
| Google Cloud OAuth client for rclone | Google Cloud Console project (a Desktop app client, published "In production") | Create a new client and edit the `gdrive` remote. Files made by an older client id are invisible to a newer one (the `drive.file` scope), so re-upload and delete the old folder in Drive by hand |
| Auth0 allow-list | Auth0 Action `GuardianEye allow-list`, secret `ALLOWED_USERS` | Re-add the IDs (section 5) |
| Epic client secret (production) and refresh tokens | Bitwarden Secrets Manager. Store the confidential client secret as a BWS secret; `GuardianEye:Epic:ClientSecretId` in app configuration holds that BWS item's id. Keep public client ids and `GuardianEye:Epic:RedirectUri` in private app configuration. One refresh-token secret per connection, named `Epic:RefreshToken:<id>`, is created and rewritten by the Health Lens | A lost client secret is regenerated in Epic's app registration. A lost or expired refresh token means signing in again (from chat, or with `--epic-connect`) |
| Plaid Production client secret and each linked bank's access token | Bitwarden Secrets Manager. Store the confidential client secret as `Plaid:ClientSecret:Prod`; the public client id belongs in `GuardianEye:Plaid:ClientId` in private app configuration. The Gateway settings hold `ClientSecretSecretId`, `TokenProjectId`, `Environment` (`Production` by default; set `Sandbox` only for test data) and optionally `PublicUrl` (defaults to `Gateway:PublicUrl`, which must be https). One access-token secret per linked bank, named `Plaid:Item:<item id>`, is created by the Finance Lens when a link completes; the database holds only its id. Sandbox access tokens do not work in Production; link each bank again after switching environments | Regenerate the Production client secret in the Plaid dashboard and update the BWS secret value. A lost access token means linking that bank again (from chat) |

The Pets Lens, the Health Lens and a local gateway run all resolve the connection the same way, from one user-level environment variable, `GuardianEye__Database__ConnectionStringSecretId` (the secret's id, which is not a secret; `setup-pets-database.ps1` sets it). No project reads another project's User Secrets. Remove any old plaintext `GuardianEye:Database:ConnectionString` from a project's User Secrets with `dotnet user-secrets remove`. If both an explicit connection string and the id are present, the explicit string wins, which is how the installed gateway service uses its own least-privilege role. A newly set variable reaches programs started afterwards (restart Claude Code and the Lenses).

Check the id with `$env:GuardianEye__Database__ConnectionStringSecretId`; it is the Bitwarden secret ID, not the connection string. The Gateway settings file contains the generated password for its restricted database role; do not paste its contents anywhere.

### Naming secrets in Secrets Manager

Config and User Secrets refer to a secret by its id, never its name, so a name is only a label for people. A new installation must set its own BWS secret ids; giving a secret the same name does not make GuardianEye find it. Keep labels predictable:

| Shape | Use | Examples |
|---|---|---|
| `<Service>:<Field>:<Environment>` | One account per service | `Plaid:ClientSecret:Prod`, `Plaid:ClientSecret:NonProd` |
| `<Service>:<Instance>:<Field>:<Environment>` | One account per instance of a service, such as a health system | `Epic:Summa:ClientSecret:Prod`, `Epic:Summa:ClientSecret:NonProd` |
| `<Service>:<Kind>:<id>` | Generated per record by the app | `Plaid:Item:<item id>`, `Epic:RefreshToken:<id>` |
| `<Provider>:<Field>` | A login for a bill or account provider; no environment | `FirstEnergy:Password` |

Rules: put the environment last and write it explicitly as `Prod` or `NonProd` when a credential has an environment. Words are PascalCase and separated by colons. A name never contains a secret value. Renaming a secret is safe because nothing looks it up by name; the id stays the same.

For example, rename `Plaid:Prod:ClientSecret` to `Plaid:ClientSecret:Prod`, `Epic:Summa:ClientSecret` to `Epic:Summa:ClientSecret:Prod`, and `Epic:Summa:NonProd:ClientSecret` to `Epic:Summa:ClientSecret:NonProd`. Rename `Epic:ClientSecret:Sandbox` to `Epic:Default:ClientSecret:NonProd` if it is the default non-production client secret.

`GuardianEye:Epic:ClientSecretId` is an app-configuration key whose value is the BWS id of the secret that contains the actual confidential client secret. It is not the name to give that BWS secret; name the BWS item for the credential it contains (for example, `Epic:Default:ClientSecret:Prod` when that is its verified role). `GuardianEye:Epic:RedirectUri` is a callback setting, not a BWS credential. Keep it in User Secrets for local development and in the Gateway's protected settings for the installed service.

OAuth client ids, application ids, and redirect URIs are configuration values, not credentials. Keep them in User Secrets locally and in the Gateway's protected settings when deployed; do not put real values in checked-in `appsettings.json`. The Gateway installer copies `GuardianEye:Epic:*`, `GuardianEye:Epic:Systems:*`, `GuardianEye:Plaid:*`, and `GuardianEye:Oracle:*` settings into the protected file. Use `GuardianEye:Epic:Systems:<n>:ClientId` for a Healow public client id. Until Oracle settings are consumed by an integration, keep its values under `GuardianEye:Oracle:ApplicationId`, `GuardianEye:Oracle:ClientId`, and `GuardianEye:Oracle:RedirectUri` in private configuration; the current code does not read them yet.

## 4. Backups

What happens each night at 03:00 (scheduled task `GuardianEye backup`, runs as you while signed in; a missed run starts when the PC is next on):

1. `pg_dump` of the whole database, checked by reading it back with `pg_restore --list`.
2. The last 14 dumps are kept in `C:\Dev\backups`.
3. The dump and the documents folder are copied to Google Drive through rclone's encryption layer, so Google only holds ciphertext. It uses `copy`, never `sync`, so a deletion here cannot erase the off-site copy.
4. Off-site dumps older than 30 days are pruned.

Check it worked: open `C:\Dev\logs\guardianeye-backup.log`. A good night ends with `Off-site OK`. A line starting `FAILED:` says why. Common causes: rclone token expired, PC was off, Google Drive full.

One-time rclone setup (already done on this PC): `winget install Rclone.Rclone`, then `rclone config` to make a `drive` remote named `gdrive` (scope `drive.file`, your own client id) and a `crypt` remote named `gdrive-crypt` pointing at `gdrive:guardianeye-backups`. Save the crypt password and salt in Bitwarden.

Restore test (done once, 2026-12-05: all 13 tables matched, but the script then compared only the `core` and `pets` schemas, so Health data had not been proven restorable; it now compares every schema, and the next run should be done by hand): run `.\scripts\restore-test.ps1`, enter the `postgres` password, and look for `RESTORE TEST PASSED`. It uses a scratch database and drops it afterwards.

Not yet covered: the second copy is Google Drive only, and the free space is shared with your other Google files (100 GB plan). Photos and videos would not fit; see the media proposal.

## 5. People and sign-in

Two checks must both allow a person: Auth0 (the Action) and the gateway (its own list).

**Add a person**

1. Have them open the connector and try to sign in once. It will be refused, but Auth0 still creates the user.
2. In Auth0 go to User Management, then Users, and copy their ID (for Google it looks like `google-oauth2|123...`).
3. Auth0: Actions, Library, `GuardianEye allow-list`, Secrets. Append the ID to `ALLOWED_USERS` (comma-separated, no spaces needed), save, and click Deploy.
4. Gateway: add three User Secrets with the next free N: `Gateway:Users:N:Subject`, `:Name` and `:Access` (`read` or `write`). The Subject is issuer-qualified and must match exactly: `https://dev-3whwo1hn1icqjdaa.us.auth0.com/|google-oauth2|<their id>` (note the trailing slash and the `|` after it). Example: `dotnet user-secrets set "Gateway:Users:2:Subject" "<value>" --project GuardianEye.Gateway`.
5. Run `install-gateway-service.ps1 -SkipPublish` in an elevated terminal, then have them sign in again.
6. For health data, give them a person record and link their login to it (run from the repo folder; the login is the same `https://dev-3whwo1hn1icqjdaa.us.auth0.com/|google-oauth2|<their id>` string as in step 4):
   `dotnet run --project GuardianEye.Lens.Health -- --add-person "Name"`
   `dotnet run --project GuardianEye.Lens.Health -- --link-account "<login>" --person "Name"`
   Without this link they can reach the gateway but see no health records.

**Remove a person**: delete their ID from the Action secret (redeploy) and from User Secrets, then re-run the installer. Their person record and any records stay; to stop access, delete their `core.person_account` row (and revoke shares).

**Health access rules** (ADR-0017, the short version): a person sees their own records, a child's records if they are the child's guardian, and records another person has shared with them. A child never sees a parent's records unless the parent shares them. Sharing is revocable at any time by the person it protects, their guardian, or the person it was shared with. Sensitive records (mental health and similar) are excluded from a share unless it says so. Every look at someone else's records is logged, and each person can ask for the log.

- Rename a person: `dotnet run --project GuardianEye.Lens.Health -- --rename-person "Old name" --to "New name"`. Everything is keyed by the person's id, so records, sign-in links, shares and Epic connections follow. Restart the lens (reconnect with /mcp) so running copies pick up the name.
- Add a child: `dotnet run --project GuardianEye.Lens.Health -- --add-person "Child"`, then `--add-guardian "Parent" --child "Child"` for each guardian.
- Share records: ask the local Claude Code (Health Lens connected) to share, for example "share my health records with Bunny, standard only". Sharing is local only on purpose, so a phone assistant cannot widen access.
- See and revoke shares: `list_health_shares` and `revoke_health_share`, which also work from the phone.
- Who has looked at my records: `get_health_access_log`.

**Health import:** put the file in `C:\Dev\guardianeye-documents\Pending`, then ask the local Claude Code to import it for the right person and provider (register a provider first with `add_health_provider`; mark psychiatry practices `sensitive`). A FHIR bundle (`.json`) becomes records; PDFs and XML are kept as documents. Rows are never overwritten: a changed record becomes a new version.

**Shepherd Pet Portal import:** the owner's portal session is the source. The Shepherd Open API requires a clinic-issued API key and clinic participation, so the owner import does not call it. Have the owner sign in themself in a browser; never handle their password or email verification code. Use only records visible there, summarize the visits, weights, and vaccinations to import, and get confirmation before calling the local-only `import_pet_portal_records` tool. The tool validates the selected pet's records, stores a private JSON snapshot under the document root's `pets` folder, and links imported claims to it. It is not exposed by the remote Gateway. Portal users may see vaccine history and line-item service history without complete SOAP notes or lab results; request missing records from the clinic. This workflow has not yet been verified against a live client portal.

**Running the tests:** `.\scripts\create-test-database.ps1 -Run` creates a scratch database (once) and runs the access and import tests against it. The tests never touch the real database.

**Auth0 settings that matter** (they are easy to break):

- API identifier must equal the gateway's public MCP URL: `https://guardian-host.tailf2c9db.ts.net/mcp`. A mismatch gives "Service not found".
- Resource Parameter Compatibility Profile and Dynamic Client Registration are on. The API's user-access policy authorizes applications, and offline access is allowed. A missing setting gives "Client is not authorized to access resource server".
- The Google connection is promoted to domain level.
- The Action is attached to the post-login flow. It was applied on 2026-12-05. A refusal test with a third Google account has not been run yet.
- The old `guardianeye-mcp` API is probably deletable; not confirmed.

### Prevent Claude connector retries from filling the application limit

Claude's `Register automatically` option uses Auth0 Dynamic Client Registration (DCR). A new authorization attempt can create another Auth0 application, and Auth0's Free tenant limit is 10 applications. Use Claude's stable published client identity (CIMD) for this connector instead:

1. In Auth0, open **Settings → Advanced** and enable **Client ID Metadata Document Registration**, then **Dynamic CIMD Registration**. Auth0 introduced dynamic CIMD registration as an Early Access feature in October 2026 (not independently confirmed here); review the current Early Access terms before enabling it. Keep the existing Dynamic Client Registration setting enabled for clients that still need DCR.
2. In Claude, remove the existing GuardianEye custom connector and add it again with the same public `/mcp` URL. Under **OAuth client**, select **Use Claude's published identity** (not **Register automatically**); confirm the option exists in your Claude app first, because it was not confirmed here. Complete sign-in. Each household member completes sign-in with their own account.
3. Verify both members can sign in and make a read-only request. Retry sign-in once and confirm the Auth0 application list does not gain another Claude client. Auth0 CIMD requires a working HTTPS metadata URL and redirect URI match. This tenant uses a post-login Action; Auth0 documents that active legacy Rules can prevent CIMD sign-ins, so confirm there are no active Rules.
4. After successful verification, identify the old duplicate Claude DCR applications by client ID and delete only those known duplicates in **Applications → Applications**. Preserve GuardianEye's regular applications and any client still in use. Deleting the old records frees the existing slots; switching the connector alone does not remove them.

**Check and clean up with a script.** `scripts\auth0-claude-clients.ps1 -Domain <tenant domain>` reports whether the tenant advertises CIMD and Dynamic Client Registration (no credential needed). With a Management API credential (see `Get-Help scripts\auth0-claude-clients.ps1`) it also shows how many of the tenant's application slots are used and which applications are Claude registrations (named `Claude`, not first-party). Nothing is deleted unless you pass `-Prune <client id>[,<client id>]`; each id must be in that Claude list, each delete asks for confirmation, and `-WhatIf` previews. Auth0 does not say which device a registration belongs to, so a deleted one means that device removes and re-adds its connector.

If CIMD is unavailable or the sign-in check fails, restore the connector using **Register automatically** and the existing DCR setting. Do not delete an Auth0 application unless its client ID has been confirmed to be an obsolete Claude DCR registration.

References: [Claude connector OAuth client options](https://support.claude.com/en/articles/11176164-use-connectors-to-extend-claude-s-capabilities) and [Auth0's CIMD setup and limitations](https://auth0.com/blog/registering-mcp-clients-with-cimd-in-auth0/).

## 6. Common jobs

**After a new migration (new tables):** apply it (`dotnet run --project GuardianEye.Gateway -- --migrate` applies core, pets, health and finance; the Pets and Health Lenses have their own `--migrate` for their schemas), then run `install-gateway-service.ps1 -SkipPublish` (elevated) so the gateway's database role gets its permissions on the new tables.

**After changing gateway code:** run `install-gateway-service.ps1` (elevated). It publishes and restarts the service.

**After changing Pets Lens code (Claude Code on this PC):** stop the Lens (`Stop-Process` on the `dotnet` process running `GuardianEye.Lens.Pets.dll`), run `publish-pets-lens.ps1`, then reconnect in Claude Code with `/mcp`. Publishing fails while a client holds the DLL.

**Connecting a health record for passive refresh (Epic or Oracle Health), from chat:** ask the assistant, for example "connect my health-system record for <provider>". It calls `start_epic_connection` and returns a sign-in link. Open it on any device, sign in with your own patient-portal account, and a page says you can close the tab. A guardian can do the same for a child. The provider must already exist (`add_health_provider`, local only), and the health system's address must be listed in the gateway's configured portal systems below. The link works once and expires in about 10 minutes; if it expires, ask again. `--epic-status` shows the result. This path ends in the same place as `--epic-connect`: a refresh token in Secrets Manager and a connection row that `--epic-sync-all` refreshes.

*One-time setup for connecting from chat (the gateway finishes the sign-in, so it needs what the Health Lens CLI has).* In the User Secrets of `GuardianEye.Gateway`, set `GuardianEye:Epic:ClientId`, `GuardianEye:Epic:ClientSecretId` to the BWS id for the confidential client secret, `GuardianEye:Epic:RedirectUri` (`<PublicUrl>/epic/callback`, the registered callback) and `GuardianEye:Epic:TokenProjectId`, plus one entry per health system: `GuardianEye:Epic:Systems:0:FhirBase` (its FHIR R4 address), optionally `GuardianEye:Epic:Systems:0:Name`, and, when its client secret differs from the default, `GuardianEye:Epic:Systems:0:ClientSecretId`. For a public SMART client using PKCE, set `PublicClient=true` and `ClientId` directly in private configuration; do not put the public client id in BWS or configure a client secret for that public client. If SMART authorization/token endpoints use a separate host, set `TrustedAuthorizationHost` to the verified host from that tenant's SMART metadata; this host is only trusted for the configured FHIR system. Client ids are saved on their connections so scheduled refresh uses the same id and never reads or sends a secret for a public client. The `list_connectable_health_systems` tool gives assistants the configured names and addresses, so they never have to guess one. The first settings are the values the Health Lens already has in its own User Secrets (`dotnet user-secrets list --project GuardianEye.Lens.Health`; do not paste the output). Then set `BWS_ACCESS_TOKEN` in your elevated session, make sure `bws.exe` is on the machine PATH (the service account does not use your user PATH), and run `install-gateway-service.ps1` (or add `-SkipPublish` for settings only). The installer copies those ids into `gateway.settings.json`, adds the machine-account token to that file (readable only by SYSTEM, Administrators and the service) and lets the service write to the Pending, Processed and `health` folders of the document root. If the client id, token project id, HTTPS callback or systems list is missing, the tool says it is not set up and nothing else changes. If the callback page says the sign-in did not complete, read `C:\Dev\logs\guardianeye-gateway.log`.

**Healow system settings:** In the gateway's private per-system settings, set `Name` to the practice name, `FhirBase` to that tenant's HTTPS FHIR R4 base, `ClientId` to the registered public client id, and `PublicClient=true`. If SMART metadata uses an authorization host separate from the FHIR host, set `TrustedAuthorizationHost` to the verified host. Do not configure a client secret for a public PKCE client. Keep the selected practice name, tenant endpoint, organization identifier, and app registration details in private configuration. Verify connection and record import only through an authorized patient sign-in in the private deployment.

**Linking a bank (Plaid), from chat:** ask the assistant, for example "link my bank". It calls `start_plaid_link` and returns a link to the gateway's own page (`<PublicUrl>/plaid/link?state=...`). Open it on any device, sign in to the bank in Plaid's window, and the page says it is linked. Only the person themself, or a guardian of a child, can link; the link works once and expires in about 10 minutes. The accounts and transactions are then readable with `list_finance_accounts`, `get_account_balances` and `get_transactions`, visible to the owner, an active guardian, and anyone granted the `finance` domain (the same `core.access_grant` rules as health). `list_plaid_connections` shows each bank's status; a bank marked needs-reconnect is re-signed-in with `start_plaid_link` passing its item id as `reconnectItemId`. New transactions arrive when Plaid sends a `SYNC_UPDATES_AVAILABLE` webhook to `<PublicUrl>/plaid/webhook` (accepted only with a valid signed `Plaid-Verification` header); `sync_finance_item` pulls on demand. A background pass in the gateway (every 15 minutes) is the safety net: it syncs any active bank whose last sync failed, that has never synced, or that has not synced for 24 hours, backing off to at most 6 hours between attempts for one that keeps failing. So a missed or failed webhook heals itself; `list_plaid_connections` shows the last error while it is failing. Replaying a sync is safe: a changed transaction keeps its old version and a removed one is kept as history.

*One-time setup:* get Plaid Production access. Put the public client id directly in the Gateway User Secrets as `GuardianEye:Plaid:ClientId`; create only the confidential secret in Bitwarden Secrets Manager as `Plaid:ClientSecret:Prod`. Set `GuardianEye:Plaid:ClientSecretSecretId` to that BWS item's id and `GuardianEye:Plaid:TokenProjectId` to the project where new access-token secrets are created. Production is the default; set `GuardianEye:Plaid:Environment` to `Sandbox` only when intentionally using test data, and configure the matching sandbox client id and client-secret id. Set `BWS_ACCESS_TOKEN`, make sure `bws.exe` is on the machine PATH, and run `install-gateway-service.ps1` (or add `-SkipPublish`), which copies the configuration into `gateway.settings.json` with the machine-account token. Create the `finance` tables first with `dotnet run --project GuardianEye.Gateway -- --migrate` (it finds the database the same way the Lenses do, through `GuardianEye__Database__ConnectionStringSecretId`, and needs `BWS_ACCESS_TOKEN`; it also brings core, pets, health and finance up to date, and is safe to repeat): the installer grants the gateway's database role on the `finance` schema and fails if it does not exist yet. No webhook address needs registering in the Plaid dashboard, because each link request carries it. A bank linked in Sandbox has a Sandbox access token and must be linked again after switching this gateway to Production. In Sandbox use Plaid's test institution and credentials from Plaid's docs; Sandbox data is made up. If the page says linking did not finish, read `C:\Dev\logs\guardianeye-gateway.log`. Not yet verified end to end against Plaid: after deployment with Production credentials, complete one authorized live bank link and confirm that account and transaction data sync.

**Connecting a health record at the PC (Epic, `--epic-connect`):** publish the Health Lens, then run `dotnet GuardianEye.Lens.Health.dll --epic-connect --epic-base <the system's FHIR R4 address> --person "Name" --provider "Name"` and sign in on the health system's page. This saves a refresh token and imports the record. `--epic-sync-all` then refreshes every connection with no sign-in; `scripts\sync-epic.ps1 -Register` schedules it daily at 06:00. `--epic-status` lists each connection's last sync and which need a new sign-in. Epic retires a refresh token each time it is used, and the health system sets how long an unused sign-in lasts, so a connection that cannot refresh is marked needs-reconnect and skipped until you connect again (from chat or with `--epic-connect`). The sandbox cannot be connected: it holds made-up patients. Epic issues a client secret per health system and environment (generated in the app's Manage Keys dialog when the system is activated). Save each in Secrets Manager and pass the production one's id as `--epic-secret-id <id>` when connecting; it is stored on the connection and used by `--epic-sync-all`. Without the option a connection uses `GuardianEye:Epic:ClientSecretId`. Epic production apps need an https redirect: register `<PublicUrl>/epic/callback` and set `GuardianEye:Epic:RedirectUri` to that same address in the Health Lens user secrets. The gateway hands a `state` it did not issue on to the local sign-in on port 8765, so this path keeps working; it needs the Health Lens on the same PC as the browser you sign in with.

**Phones and AI clients cache the tool list.** After a tool is added or renamed, start a new chat or toggle the connector.

**Reboot:** the gateway and Postgres start on their own (untested after a real reboot as of 2026-12-05). After a restart, check `Get-Service GuardianEyeGateway` and open `https://guardian-host.tailf2c9db.ts.net/healthz`. It should return `{"status":"ok"}`.

## 7. When something breaks

Which version is running: every build is stamped with its git version. Ask the assistant "what version of GuardianEye is running?" (it calls `get_guardianeye_version`), or read the `GuardianEye starting:` line at the top of the gateway log. A value like `v2026.12.08` is that release exactly; `v2026.12.08-3-g1a2b3c4` is 3 changes after it at commit `1a2b3c4`; `-dirty` means it was published with uncommitted changes. Put the value in any bug report. It reflects the working copy at the time you ran the publish script, so a service you have not republished still shows its old version.

| Symptom | Check |
|---|---|
| Phone AI says the connection is not responding | `Get-Service GuardianEyeGateway`, then `/healthz` locally (`http://127.0.0.1:5180/healthz`) and publicly. Local good and public bad means Funnel: `tailscale funnel status` |
| Tailscale CLI says `unexpected state: NoState` | First confirm the local gateway is healthy at `http://127.0.0.1:5180/healthz`. Then check `Get-Service Tailscale` and `Get-Process tailscale-ipn -ErrorAction SilentlyContinue`. If the Tailscale service is running but the process check returns nothing, launch the Windows UI client with `Start-Process "$env:ProgramFiles\Tailscale\tailscale-ipn.exe"`, wait about 20 seconds, then run `tailscale status` and `tailscale funnel status` again. On this PC (2026-12-08), launching the missing `tailscale-ipn.exe` changed the state from `NoState` to `Running` and restored the existing Funnel configuration. No Funnel reset or reauthentication was needed. |
| Funnel not serving | After Tailscale is in the `Running` state, check `tailscale funnel status`. If Funnel is actually disabled, run `tailscale funnel --bg 5180`; Funnel must be enabled for the tailnet. |
| Signed in but the tools fail with 403 | The person is missing from `Gateway:Users` in User Secrets, or the installer was not re-run |
| "access_denied" at the sign-in page | Their ID is not in the Action's `ALLOWED_USERS` (or the Action is broken) |
| Gateway will not start | `C:\Dev\logs\guardianeye-gateway.log`. Usual causes: bad settings file, Postgres not running, port in use |
| Gateway cannot reach the database | `Get-Service postgresql-x64-17`; role permissions after a migration (section 6) |
| AI client does not use the pet tools unless told to | New chat or toggle the connector. The server sends instructions telling clients to use these tools for any pet question; clients vary |
| Backup log shows FAILED | Read the message. Token expired: `rclone config reconnect gdrive:`. rclone missing: `winget install Rclone.Rclone` |

Audit trail: every create, update, import and delete is in `pets.change_log` with before and after values, who did it and where from. It is append-only: the database refuses updates and deletes on it (the trigger itself has not been exercised). The gateway log also records each remote tool call and who made it, without the arguments.

## 8. If the PC is lost or replaced (untested end to end)

The pieces are tested individually (restore into a scratch database worked). The full sequence below has not been rehearsed, so treat it as a guide and expect to adjust.

1. Install: PostgreSQL 17, the .NET SDK, Tailscale (same machine name, `guardian-host`, so the public URL does not change), rclone, and git. Clone the repo.
2. `setup-pets-database.ps1` to create the database, the `guardianeye` role and empty tables.
3. `rclone config`: recreate `gdrive` and `gdrive-crypt` with the saved crypt password and salt.
4. Download the newest dump from `gdrive-crypt:guardianeye-backups/db` and the folder `documents` into `C:\Dev\guardianeye-documents`.
5. As `postgres`, restore the dump over the new database with `pg_restore --clean --if-exists -d guardianeye`. Do not use `--no-owner` here, so the `guardianeye` role keeps ownership.
6. Re-enter Gateway User Secrets and set the `GuardianEye__Database__ConnectionStringSecretId` user environment variable; restore the shared connection string to Bitwarden.
7. Run `install-gateway-service.ps1` (elevated), then re-enable Funnel.
8. Run `restore-test.ps1`-style row counts against the restored data, and ask a pet question from your phone.

If the machine name or the public URL changes, the Auth0 API identifier, `Gateway:Audience` and `Gateway:PublicUrl` must all change to match, and each person reconnects the connector.

## 9. Open items

- Reboot test of the service and Funnel.
- Third-account refusal test of the Auth0 Action, and a check that you and Bunny still sign in.
- Disk encryption (BitLocker or device encryption) on this PC has not been confirmed.
- Health checks and alerting (ADR-0013), a UPS, and a sleep-setting check are not done.
