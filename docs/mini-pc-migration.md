# Move GuardianEye to a Windows mini-PC

Plan a maintenance window. Keep the original host and its endpoint available until you have rehearsed the restore and can return traffic to it. Use the same released revision for the first cutover so you can isolate migration problems from application upgrades.

## Prepare the replacement

1. Install Windows updates and the prerequisites in the [host quickstart](quickstart-host.md). Use [the operations guide](operations.md#2-the-scripts) to choose durable locations for the service, Lens builds, logs, documents, and backups. Keep PostgreSQL and the Gateway's listener on loopback.
2. Retrieve the private configuration inventory and confirm that you can access the off-host backup, the rclone crypt password and salt, the identity provider, the Tailscale tailnet, and any configured provider registrations without the original PC. Inventory the configured Lens and integration settings, scheduled tasks, and the public callback URLs. Keep the inventory in private storage.
3. Issue a replacement Bitwarden Secrets Manager machine credential with access to the required projects. Follow the database bootstrap in the [quickstart](quickstart-host.md) on the new host. Start with an unset database secret ID so bootstrap generates a new login password. Create a separate Bitwarden database connection secret for the new host and leave the original secret available for rollback. Re-enter the required User Secrets using the private inventory. Keep the old service settings file and machine token off the replacement.
4. Recreate the encrypted rclone remote. Download a known-good dump and restore documents into the replacement document root. Verify the dump with `pg_restore --list` and check the return code for each rclone copy. Keep provider sync tasks and Funnel disabled while rehearsing. Omit the Gateway's Plaid settings in the replacement environment so its in-process retry service cannot refresh live bank connections. Local reads of restored Finance data still work. Leave live Epic and other provider connector settings inactive during the rehearsal.

## Restore and verify locally

The bootstrap creates an initial database. Restore into a separate empty database owned by the newly provisioned `guardianeye` role. On the replacement, run the following with PostgreSQL 17 binaries on PATH. Use a fresh target name and replace the example dump path. Each command must complete successfully before continuing.

```powershell
createdb -h localhost -U postgres -O guardianeye guardianeye_move
if ($LASTEXITCODE -ne 0) { throw 'Could not create the empty restore database. Verify the role and choose an unused database name.' }
pg_restore -h localhost -U postgres -d guardianeye_move --role=guardianeye --no-owner --no-privileges --single-transaction 'C:\private-staging\guardianeye-final.dump'
if ($LASTEXITCODE -ne 0) { throw 'The archive did not restore. Inspect the PostgreSQL output and resolve the reported error before starting GuardianEye.' }
```

The restore runs as the new app role so it owns the restored tables. The installer recreates service grants. [PostgreSQL 17 pg_restore reference](https://www.postgresql.org/docs/17/app-pgrestore.html).

1. Privately update the new Bitwarden connection secret to point to the restored database. Verify the replacement's Gateway and local Lenses all use that secret ID and that no direct connection override points at the bootstrap database or old host. Confirm that the `guardianeye` role is neither a superuser nor granted `BYPASSRLS`.
2. Compare table counts in `core`, `pets`, `health`, and `finance` to the backup inventory. Sample document hashes and open representative documents through the appropriate local Lens. Keep any record identifiers and counts in the private rehearsal log.
3. Run `scripts/republish-all.ps1` with the chosen paths to apply migrations, reinstall the service and its database grants, and publish the local Lenses. Confirm the expected version and a 200 response at `http://127.0.0.1:5180/healthz`. Check local Lens access and the Gateway log before enabling public traffic.

## Cut over and retain a rollback point

1. During the maintenance window, pause imports, provider sync jobs, and client writes on the original host. Stop its Gateway and close local Lens sessions so the database and document store cannot change during the final backup. Run the [backup](operations.md#4-backups), require a successful off-host upload, and repeat the restore and verification against that final snapshot using a fresh target database. Preserve the rehearsal database separately until the final validation succeeds.
2. Disable Funnel on the old host. Identify the new device's actual HTTPS address in the tailnet. If the address changes, update the Gateway's private public URL, OAuth audience and metadata, Auth0 API and allowed redirect settings, and any affected provider callback registrations before enabling Funnel. Reinstall the Gateway after changing private settings. Update each connector's MCP URL and sign in again where needed. See [remote verification](quickstart-host.md#7-enable-funnel-and-verify-the-host).
3. From a separate device, confirm the public health response, rejection of unauthenticated MCP requests, and successful authorized read-only requests to the Lenses you use. Verify an opened document and the expected permissions. Keep new writes and provider syncs paused until those checks pass, then enable them on the replacement only. Re-enter the held provider settings and rerun the Gateway installer with `-SkipPublish` before enabling refresh jobs. Recreate backup and refresh tasks and verify their first successful runs.
4. If validation fails before writes resume, disable the replacement's Funnel and tasks, restore the original provider and identity settings if they changed, and restart the original Gateway, Funnel, tasks, and connectors. If the replacement accepted writes or refreshed a provider token, stop both sides and reconcile the new records and token state before routing clients back.
5. After the replacement has passed verification and a scheduled backup, retire the original access in a controlled window. Revoke the old machine credential once no remaining service uses it. Record private notes on recovery time, the snapshot used, callback changes, and any manual steps.
