# Availability, backup, and recovery for the always-on home node

- Status: Accepted (backups built and restore-tested; monitoring, key recovery and a full recovery rehearsal not yet)
- Date: 2026-12-04

## Context

The desktop PC is intended to run GuardianEye continuously. It is not a datacenter: power loss, Windows updates, sleep settings, disk failure, network outages, and accidental shutdowns can interrupt access or threaten the only copy of household records.

## Decision

Treat availability and recoverability as first-class requirements before importing irreplaceable data.

- Configure the PC not to sleep while plugged in; allow display sleep independently.
- Configure services/containers to start automatically after reboot and restart on failure.
- Add health checks for PostgreSQL, the Gateway, Lenses, storage, and remote reachability.
- Back up PostgreSQL and source documents on a schedule, encrypting the backups; test restoration, not just backup creation. Built: `scripts/backup-guardianeye.ps1` (nightly dump, encrypted rclone copy to Google Drive) and `scripts/restore-test.ps1`; see the [operations guide](../operations.md).
- Keep at least one encrypted backup copy physically separate from the PC. Do not store the only backup on the same disk or in the same physical location.
- Keep backup encryption keys recoverable independently of the failed host, with access restricted to the household owner.
- Document recovery steps for Windows reinstall, disk replacement, Bitwarden token revocation/rotation, and mini-PC migration.
- Start with modest retention and storage monitoring; alert before disk exhaustion.

A UPS is recommended when practical but is not a purchase prerequisite for the initial implementation.

## Consequences

- A home internet or power outage interrupts remote access but must not corrupt persisted data.
- Recovery time and data-loss objectives should be documented before production use.
- A mini-PC migration is a restore-and-redeploy operation, not a database redesign.
