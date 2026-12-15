# Recover GuardianEye after losing the Windows host

Use this runbook after a disk failure or Windows reinstall. Start on a clean Windows host with access to an encrypted off-host backup. For a planned move with the old computer still available, use the [mini-PC migration runbook](mini-pc-migration.md).

## Gather what you need

- The repository and the backup's GuardianEye version or commit, Windows administrator access, PostgreSQL 17 and its new administrative account, the .NET SDK in `global.json`, Git, rclone, the Bitwarden Secrets Manager CLI, and Tailscale.
- Independent access to the Google Drive account and the OAuth client used by the backup's rclone Drive remote. Recover the crypt password and salt from Bitwarden. Use a separate device to verify that you can sign in and complete recovery or MFA without the failed host.
- Independent access to Bitwarden Secrets Manager projects, Auth0, the Tailscale tailnet, and any configured provider registrations. Recover the private settings inventory from the encrypted configuration backup when available, or from the household's independently stored private inventory. It should identify Lens and Gateway settings, storage paths, backup schedule, public callbacks, and BWS secret and project IDs. If required settings cannot be recovered independently, reconstruct them from their respective admin consoles before returning the service to users.
- A private staging directory on an encrypted disk. Keep the decrypted files and rehearsal notes in this directory or in approved private storage. Use a fresh document root and recovery database so an incomplete restore can be inspected and retried without combining it with another install.

## Retrieve the database and documents

1. Re-create the Drive and crypt remotes using the [rclone setup in Operations](operations.md#4-backups). Keep the Drive account, OAuth client, crypt password, salt, and crypt naming options consistent with the backup. List the decrypted files before choosing a snapshot. If you cannot list recognizable names, check the destination and crypt settings before proceeding.
2. Select the latest completed backup you trust. Record the UTC snapshot time and dump name privately. Replace the example remote, staging paths, and dump name in these commands. Check each exit code before continuing.

   ```powershell
   rclone lsf 'gdrive-crypt:<backup-folder>/db'
   rclone copyto 'gdrive-crypt:<backup-folder>/db/<dump-name>.dump' 'C:\private-staging\guardianeye.dump'
   rclone copy 'gdrive-crypt:<backup-folder>/documents' 'C:\private-staging\documents'
   pg_restore --list 'C:\private-staging\guardianeye.dump'
   ```

3. The document backup is a cumulative copy. Use the restored database's document rows to identify referenced files. Verify that each referenced file exists with a matching SHA-256 digest before serving the restored store. Set aside any unreferenced files for private reconciliation.

## Rebuild locally

1. Follow the [host quickstart](quickstart-host.md) for the base tools and database bootstrap. Issue a fresh BWS machine credential for the host and, if the Gateway uses Secrets Manager, a fresh access token for the Gateway's own machine account (see [Gateway secrets access](operations.md#gateway-secrets-access)), and have the bootstrap generate a new app-role password and database connection secret. Use a private elevated session for provisioning. Revoke the lost host's machine credentials (the host token and the Gateway token) and rotate other exposed credentials if the old machine is untrusted. Use the supported provisioning scripts to generate the Gateway database credential and installed settings.
2. Restore into a fresh empty database owned by the app role. Follow the [migration runbook's restore and verification commands](mini-pc-migration.md#restore-and-verify-locally), substituting your recovered dump and target database name. Point the new database connection secret at the recovered database before applying migrations. Reapply the documented grants and use the recovered document root when publishing. Never run the restore against an active database.
3. Re-enter the applicable [private settings](operations.md#3-secrets-where-each-one-lives) and publish the Lenses. For this local verification, omit live Plaid settings from the Gateway and keep other provider connectors and sync tasks inactive. Install the Gateway with the normal service installer so it reapplies file permissions and database grants. Check the local health endpoint and review the private service log before enabling public access.
4. Compare every schema and table with the backup's private verification inventory, if available. When the original host is unavailable, compare against an independent scratch restore of the same dump before migrations, then confirm the migrations and app access on the recovery database. Open a representative restored document and exercise authorized queries for each configured Lens. Include an access denial check with a disallowed identity.
5. Apply [the endpoint and callback steps](mini-pc-migration.md#cut-over-and-retain-a-rollback-point) for Tailscale Funnel, OAuth, provider callbacks, and connector reauthorization. When recovering production, restore the live provider settings only after local verification passes. During an isolated rehearsal, use test credentials and callbacks to verify integrations without contacting production providers. If a provider credential is unrecoverable, rotate it or reconnect through the provider and verify the integration before use.
6. Re-register the backup task with the replacement host's settings. Run one backup and check the log and encrypted destination. Keep the source recovery snapshot available through verification, then clear decrypted staging files according to the household's private data retention practices.

## Record the clean-host rehearsal

Run this procedure on an isolated replacement using only off-host backups and independently recoverable access. Record the following in the private operations log and share a redacted result on the tracking issue.

| Field | What to record |
| --- | --- |
| Latest rehearsal | UTC date, backup version, and recovery environment |
| Recovery point objective (RPO) | Target and observed data-loss window, measured from the latest recoverable record or verified backup timestamp to the simulated loss |
| Recovery time objective (RTO) | Target and elapsed time from simulated loss or declared start to verified Gateway and representative Lens access. Record any external waiting time |
| Verification | Decryption, every schema, referenced files, local health, authorized and denied access, provider callbacks, and the first replacement backup |
| Manual steps and problems | Setup gaps, recovery workarounds, and follow-up issues |

The clean-host rehearsal and measured RPO/RTO are pending. Record actual results after the [off-host restore rehearsal](https://github.com/jakehayes12798/guardian-eye/issues/45).
