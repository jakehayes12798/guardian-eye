# Encrypt the GuardianEye document store

The Pets and Health Lenses and the Gateway can encrypt retained source documents with a shared key.
Call recordings are always stored encrypted: importing one is refused until this key is configured.
`--encrypt-document-store` and `--verify-document-store` cover recordings as well as documents.
Existing database references, SHA-256 digests of the original bytes, and deduplication continue to work.
Document metadata remains in PostgreSQL. Run the host and encrypted backups with their existing disk
protection. Pending files are plaintext staging inputs until a successful import.

1. Stop the Gateway, local Lenses, scheduled sync jobs, and backups before converting an existing store.
   Take a recoverable backup. Generate 32 cryptographically random bytes and store their base64 encoding
   in Bitwarden Secrets Manager. Keep access to the key recoverable independently of this host.
2. Set `GuardianEye:Documents:EncryptionKeySecretId` to the Bitwarden secret ID in the private
   configuration for GuardianEye.Gateway, GuardianEye.Lens.Pets, and GuardianEye.Lens.Health. Use the same
   ID in each. The Gateway installer passes the reference and the machine credential to the service's
   protected settings file. The key value stays in Bitwarden.
3. With the normal database connection, document root, and BWS machine credential available, run
   `dotnet run --project GuardianEye.Gateway -- --encrypt-document-store`. This verifies each database
   reference and replaces matching legacy plaintext files in place. When running against an installed Gateway, set the existing GUARDIANEYE_GATEWAY_CONFIG environment variable to its protected settings file so the command uses the installed database, root, and key reference. It can be resumed with the same
   key after an interruption. If a file fails verification, restore it from backup before retrying.
4. Run `dotnet run --project GuardianEye.Gateway -- --verify-document-store` and check that no files
   failed. Reinstall the Gateway with the configured reference, republish or restart the Lenses, and
   re-enable scheduled jobs. Import a synthetic file and confirm it can be read with the same key.
5. Review any existing plaintext copies under `Processed`, off-host backups, and temporary staging.
   Retain or retire those copies according to the household's private retention rules. Imports with
   encryption enabled remove the successful input from `Pending` after writing the retained document.

During recovery, restore access to the original key before verifying encrypted documents. The verify
command authenticates the stored envelope and checks legacy plaintext against the original database
digest. Keep the original key available for every retained backup that uses it.
