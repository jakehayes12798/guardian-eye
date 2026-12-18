# GuardianEye host quickstart (Windows)

Start the interactive host wizard from an elevated PowerShell window under the host owner's Windows account:

```powershell
.\scripts\setup-guardianeye.ps1
```

Use the manual steps below when the wizard points to a missing prerequisite or when you need to repair an existing installation. After verification, it hands off to the [Claude Lens setup conversation](setup-lenses.md).

This guide takes a **new household's Windows PC** from a fresh checkout to a running
GuardianEye Gateway that is ready for people and data to be added. Use accounts and a
Tailscale tailnet controlled by that household. Nothing from another GuardianEye
installation should be copied into it.

The manual host setup covers PostgreSQL, Bitwarden Secrets Manager, Auth0, the
Gateway Windows service, and Tailscale Funnel. The [Lens setup conversation](setup-lenses.md)
covers connecting Claude and setting up the chosen Lenses. Check each expected
result before continuing.

**Host support today:** this procedure is Windows-only. The .NET applications and
PostgreSQL can run on Linux, but the repository does not yet provide a Linux
service installer, file-permission setup, backup schedule, or tested Linux
quickstart. Do not run the Windows PowerShell host scripts on a Linux machine and
assume the service is installed. [Linux host support](https://github.com/jakehayes12798/guardian-eye/issues/166)
is tracked separately.

## 1. Prepare the PC

Use a Windows PC with administrator access and enough free space for PostgreSQL,
documents, and backups. Select host-local folders for the Gateway program,
protected settings, logs, and documents. Use the same folders on later updates.

| `install-gateway-service.ps1` option | Stores |
| --- | --- |
| `-InstallDir` | Gateway program files |
| `-ConfigDir` | Protected Gateway settings |
| `-LogDir` | Gateway and backup logs |
| `-DocumentRoot` | Household documents |

Replace the placeholders below with absolute paths selected for the host:

```powershell
.\scripts\install-gateway-service.ps1 -InstallDir '<InstallDir>' -ConfigDir '<ConfigDir>' -LogDir '<LogDir>' -DocumentRoot '<DocumentRoot>'
```

`republish-all.ps1` accepts the same four options plus `-PetsLensDir` and
`-HealthLensDir`. Omit the Lens options to use the component publishers'
configured defaults. Reuse custom folder values on every update. The standalone
Pets, Health and Bills Lens programs use their configured log folder. The backup
script accepts `-LocalDir`, `-DocumentRoot`, `-LogDir`, and `-PgBin`; pass
them again when registering its scheduled task so the task keeps those values.
The standalone Lens publishers accept `-Output`. Keep the PC awake on AC power
and turn on full-disk encryption before storing private records.

Install these on the host, using their official installers:

| Tool | Required for | Check in a new PowerShell window |
| --- | --- | --- |
| [Git for Windows](https://git-scm.com/download/win) | Checkout | `git --version` |
| [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) | Build and migrations | `dotnet --version` (starts with `11.`) |
| [PostgreSQL 17](https://www.postgresql.org/download/windows/) | Local database | `Get-Service postgresql*` shows a running service |
| [Bitwarden Secrets Manager CLI](https://bitwarden.com/help/secrets-manager-cli/) (`bws`) | Read the database secret | `bws --version` |
| [Tailscale for Windows](https://tailscale.com/docs/install/windows) | Public HTTPS endpoint | `tailscale version` |

The scripts work in Windows PowerShell 5.1 or PowerShell 7. PostgreSQL's installer
asks for a `postgres` superuser password. Save it in your own password manager; the
setup scripts prompt for it when needed. Do not put it in the repo or a command line.

Open PowerShell as your normal Windows user, then clone and build:

```powershell
git clone https://github.com/jakehayes12798/guardian-eye.git
Set-Location guardian-eye
dotnet build GuardianEye.slnx
```

The build should finish with `0 Error(s)`. Run subsequent commands from that repo
folder. If the build fails, resolve it before creating the database or service.

## 2. Set up this household's Bitwarden project

Create or use a [Bitwarden organization with Secrets Manager](https://bitwarden.com/help/get-started-secrets-manager/).
In Secrets Manager, create a project named `GuardianEye`. Create a
[machine account](https://bitwarden.com/help/machine-accounts/) for this host, give
it **Can read** access to that project, and create its access token. Keep the token
in your password manager; Bitwarden shows it only when it is created. Install `bws`
on the machine PATH and verify `bws --version` in a new PowerShell window.

Set `BWS_ACCESS_TOKEN` in the Windows **user environment variables** for the same
Windows account that will run the setup scripts. Use Windows Settings / Environment
Variables or a password-manager-supported secret injection method; do not paste
the token into a script, shell command, `.env` file, issue, or chat. Close and reopen
PowerShell after setting it. An elevated PowerShell window must also see it:

```powershell
if ($env:BWS_ACCESS_TOKEN) { 'Bitwarden token is available' } else { 'Token missing' }
```

This check prints no token. The setup script will create a database connection
string and ask you to paste it **directly into a new Bitwarden secret** named
`GuardianEye:Database:ConnectionString` in this project. Copy that secret's ID
(a GUID) back to the script when prompted. It verifies the secret value before
saving the ID. Do not create this secret with another household's connection string.

## 3. Create the local database

From the repo folder, in PowerShell as the same Windows user:

```powershell
.\scripts\setup-pets-database.ps1 -HouseholdName "Example Household"
```

Replace `Example Household` with your household's chosen display name. The script
prompts for the local `postgres` password, creates the `guardianeye` database and
app role, asks for the Bitwarden secret ID described above, and applies the Pets
migrations. It saves the secret ID in the user-level
`GuardianEye__Database__ConnectionStringSecretId` environment variable. The final
line should say `The Pets Lens database is ready`. Restart PowerShell so the new
variable is visible.

Apply the other schemas before installing the Gateway:

```powershell
dotnet run --project GuardianEye.Gateway -- --migrate
```

Expected: `core`, `pets`, `health`, and `finance` each say `migrated`, followed by
`Database is up to date.` If `bws` or the database secret cannot be read, stop and
check the machine account's project permission, token, and saved secret ID. The
database and `bws` stay local; do not open their ports to the internet.

## 4. Prepare a public name without opening the Gateway yet

Sign in to **your own** Tailscale tailnet on the host. Name the device something
that does not disclose a person's name or address. The tailnet's full DNS name is
shown in the [Tailscale admin console](https://login.tailscale.com/admin/machines).
Write down its HTTPS base URL, for example
`https://guardian-node.example-tailnet.ts.net` (replace this example with the
name Tailscale gives your device). Call this value `PUBLIC_URL` below. Do not run
Funnel until the Gateway service is healthy and authentication is configured.

[Tailscale Funnel](https://tailscale.com/docs/features/tailscale-funnel) requires
MagicDNS, HTTPS certificates, and permission to use the `funnel` node attribute.
Tailscale may guide an admin through enabling these on the first Funnel command.
The public certificate makes the device's DNS name visible in Certificate
Transparency logs, so settle the name first.

## 5. Create this household's Auth0 tenant and API

Create a separate [Auth0 tenant](https://auth0.com/signup) controlled by this
household. In tenant **Settings → Advanced**, turn on **Resource Parameter
Compatibility Profile** and **Include Issuer in Authorization Responses**, as in
[Auth0's MCP server guide](https://auth0.com/ai/docs/mcp/get-started/authorization-for-your-mcp-server).
Record the tenant issuer as `https://<your-tenant>.auth0.com/`, including the
trailing slash. Use the exact issuer shown by your tenant's OpenID configuration.

In **Applications → APIs**, create an API whose **Identifier** is exactly
`<PUBLIC_URL>/mcp` (for example,
`https://guardian-node.example-tailnet.ts.net/mcp`). Use JWT access tokens with
RS256 signing. Configure the API to authorize the intended MCP client(s), permit
offline access if the chosen client needs refresh tokens, and enable the client
registration method that client supports. If using a social login connection,
make it available at the domain level for third-party clients. Auth0's MCP guide
covers the current client and resource settings; its dashboard labels can change.
An API identifier or audience mismatch will make sign-in fail even when the login
itself succeeds.

Choose a login connection for the household and create the **first host owner** in
Auth0. A database connection is a straightforward initial choice; Google login
also works if you configure [your own Google OAuth keys](https://developer.auth0.com/resources/labs/authentication/google-social-connection-to-login)
instead of Auth0's development keys. Copy the resulting Auth0 **user ID** from
User Management → Users. It may look like `auth0|...` or `google-oauth2|...`.
Store the ID privately. The next step needs the full issuer-qualified subject:
`<issuer>|<user ID>` (the issuer already ends in `/`).

For an additional sign-in gate, create a post-login Auth0 Action that denies users
outside a private allow-list, then deploy it into the post-login flow. Keep the
allow-list in an Action secret, not in this repository. The Gateway also checks its
own allow-list and denies unknown subjects. The [operations guide](operations.md#5-people-and-sign-in)
explains how to add more people later.

## 6. Configure and install the Gateway

Set these values in **.NET User Secrets for `GuardianEye.Gateway`**, under the
same Windows account that will run the installer. Replace every angle-bracketed
value with one from *this* household. `PUBLIC_URL` is the HTTPS base URL without
`/mcp`; the API identifier and `Gateway:Audience` include `/mcp`.

```powershell
dotnet user-secrets set "Gateway:Authority" "https://<your-tenant>.auth0.com/" --project GuardianEye.Gateway
dotnet user-secrets set "Gateway:Audience" "https://<your-node>.<your-tailnet>.ts.net/mcp" --project GuardianEye.Gateway
dotnet user-secrets set "Gateway:PublicUrl" "https://<your-node>.<your-tailnet>.ts.net" --project GuardianEye.Gateway
dotnet user-secrets set "Gateway:Users:0:Subject" "https://<your-tenant>.auth0.com/|<your-auth0-user-id>" --project GuardianEye.Gateway
dotnet user-secrets set "Gateway:Users:0:Name" "Host owner" --project GuardianEye.Gateway
dotnet user-secrets set "Gateway:Users:0:Access" "write" --project GuardianEye.Gateway
```

The sample `Subject` contains a `|` between issuer and Auth0 user ID; a Google
user ID itself also contains `|`. Paste the actual user ID exactly. `read` may be
used instead of `write` if the initial owner should only query data. Do not set
`Gateway:DevSigningKey` on a real host. The Gateway defaults to listening only on
`http://127.0.0.1:5180`; keep it that way.

Open **PowerShell as administrator while signed in as that same Windows user**.
Check that `BWS_ACCESS_TOKEN` and
`GuardianEye__Database__ConnectionStringSecretId` are both present without
printing their values. `BWS_ACCESS_TOKEN` is the host's own token; the installer
uses it only to read the database secret.

If you use document encryption, Plaid or a health portal, the gateway also needs
its **own** Secrets Manager machine account, limited to a separate project that holds
only the secrets the gateway reads. Set that up first with
[Gateway secrets access](operations.md#gateway-secrets-access); the installer refuses to
run without the gateway's token rather than reuse the host's. Then preview and install:

```powershell
$gatewayToken = Read-Host 'Gateway machine-account token' -AsSecureString
.\scripts\install-gateway-service.ps1 -DryRun -GatewayBwsAccessToken $gatewayToken
.\scripts\install-gateway-service.ps1 -GatewayBwsAccessToken $gatewayToken
.\scripts\verify-gateway-secrets-access.ps1 -IncludeConnectionSecrets -CheckWrite -OutsideProjectId '<host project id>'
```

The installer prompts for the PostgreSQL superuser password, publishes to the
selected `-InstallDir`, creates a limited `guardianeye_gateway` database role,
writes a locked-down `gateway.settings.json` in `-ConfigDir`, and starts the
`GuardianEyeGateway` Windows service. It should report that the service is running
and `/healthz` answers 200. If it does not, check
`<LogDir>\guardianeye-gateway.log` and the Windows Application event log.
Never post those logs without reviewing and redacting them.

For future releases, `scripts/republish-all.ps1` checks Gateway User Secrets for
the database BWS ID and IDs used by any configured health portal or Plaid integration. It
prompts only for missing IDs and saves them to the Gateway project before asking
for the PostgreSQL password, building, stopping services, or migrating. Enter the
Bitwarden secret ID or project ID when asked; the input is hidden. Never enter
the credential value.
Blank input or cancellation exits before services are stopped. Add
`-RepromptAllSecrets` to enter every applicable ID again, including saved IDs:

```powershell
.\scripts\republish-all.ps1 -RepromptAllSecrets
```

The script's explicit list is maintained in
`scripts/gateway-secret-prompts.ps1`; update it in the same change as Gateway BWS
ID requirements. Plaid's public client ID and health portal public client IDs come from
regular Gateway configuration, so only their BWS secret or project IDs are
prompted. Confidential health portal OAuth secrets are checked per configured system.

## 7. Enable Funnel and verify the host

Only after the local health check succeeds, run these from PowerShell on the host:

```powershell
tailscale funnel --bg 5180
tailscale funnel status
Get-Service GuardianEyeGateway
(Invoke-WebRequest http://127.0.0.1:5180/healthz -UseBasicParsing).StatusCode
```

The Funnel status should show a public HTTPS URL forwarding to local port 5180;
it must match `Gateway:PublicUrl`. The Windows service should be `Running`, and
the local health check should return `200`. If Tailscale prompts for tailnet
permission, follow its admin-console link and enable Funnel only for the intended
node. No router port forwarding or public database listener is needed.

From a device **outside** the tailnet, check the public URL and the authentication
boundary:

```powershell
Invoke-WebRequest https://<your-node>.<your-tailnet>.ts.net/healthz -UseBasicParsing
Invoke-WebRequest https://<your-node>.<your-tailnet>.ts.net/mcp -UseBasicParsing
```

The first request should return 200 and `{"status":"ok"}`. The second should
return **401 Unauthorized** without a bearer token; in PowerShell this may appear
as an exception. If it returns application data without authentication, turn off
Funnel (`tailscale funnel --bg 5180 off`) and investigate. The complete sign-in and
data-permission test happens when the interactive wizard connects the first user.

## Before adding real records

- Configure an encrypted off-host backup and perform a restore test. The
  [operations guide](operations.md#4-backups) describes the current scripts, but
  its remote names and paths are for one installation; create your own remote and
  verify the script's settings before registering its scheduled task.
- Keep Windows, PostgreSQL, .NET, and Tailscale updated. Keep the host awake and
  check disk space and service health. Only the authenticated Gateway should be
  reachable through Funnel.
- Use the [Lens setup conversation](setup-lenses.md) to choose which Lenses to
  connect before importing records or configuring providers.

For service failures and recovery, see the [operations guide](operations.md).
