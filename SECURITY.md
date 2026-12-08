# Security policy

GuardianEye handles private household data (health records, pets, bills) and runs on a home PC behind a single
authenticated endpoint. Security reports are welcome and taken seriously.

## Reporting a vulnerability

Please report privately, not in a public issue or pull request.

Use GitHub's private vulnerability reporting: open the repository's **Security** tab and choose **Report a vulnerability**.
Include what you found, how to reproduce it, and what an attacker could reach.

This is a one-person project, so replies are best effort. You will get an acknowledgement, and a fix or a decision on
how to proceed, as soon as the maintainer can manage; no response time is guaranteed.

Do not include real personal, health or financial data in a report. Describe the problem with synthetic data.

## What is in scope

- The gateway (`GuardianEye.Gateway`): sign-in and token validation, the allow-list, the Epic connect-from-chat callback.
- Authorization between household members (grants, guardianship, sensitive-record handling) in the Health and Pets Lenses.
- Handling of secrets: Bitwarden Secrets Manager access, connection strings, tokens, logs that might contain them.
- The scripts in `scripts/` that install, back up or restore the system.

Examples worth reporting: reading another member's records, a secret or one-time code written to a log, a way around the
gateway's sign-in, or a path that returns data a grant should have withheld.

## What is out of scope

- Findings that need prior access to the host PC or the owner's signed-in Windows account.
- Denial of service against a single home PC.
- Issues in third-party services (Auth0, Tailscale, Epic, Bitwarden, Google Drive) themselves; report those to the vendor.
- Missing hardening that the [architecture notes](docs/architecture/) and [ADRs](docs/adr/) already list as a known gap.

## Supported versions

Only the latest commit on `main` is supported. There are no versioned releases.

## For maintainers

The repository is public. Never commit secrets, connection strings, real records, provider names tied to a real person, or
logs from the live system. See [CONTRIBUTING.md](CONTRIBUTING.md).
