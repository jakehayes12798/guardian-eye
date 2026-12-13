# Keep the Windows host available

Apply these steps on the GuardianEye host in an elevated PowerShell session. Record the prior power and service settings privately so you can restore them if needed.

## Keep the host awake on AC power

```powershell
powercfg /getactivescheme
powercfg /query SCHEME_CURRENT SUB_SLEEP
powercfg /change standby-timeout-ac 0
powercfg /change hibernate-timeout-ac 0
powercfg /query SCHEME_CURRENT SUB_SLEEP
```

Verify that the AC sleep and hibernate idle settings are zero for the active plan. The display can still turn off. Repeat the check after switching plans. For a laptop used with the lid closed, review its plugged-in lid action in Control Panel and make sure the host has adequate ventilation. The commands change the current plan's AC settings. [Powercfg command reference](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/powercfg-command-line-options).

## Start services at boot and recover from failures

Use the [Windows host quickstart](quickstart-host.md) to install the Gateway. The installer sets delayed automatic startup and restart-on-failure. Check the installed configuration and inspect PostgreSQL and Tailscale in Services (`services.msc`). Use the installed PostgreSQL service name if it differs from the example.

```powershell
Get-Service GuardianEyeGateway, postgresql-x64-17, Tailscale
sc.exe qc GuardianEyeGateway
sc.exe qfailure GuardianEyeGateway
```

Set PostgreSQL and Tailscale to **Automatic**. In the **Recovery** tab for each service, configure **Restart the Service** for the first and second failures with a one-minute delay. Keep subsequent failures visible for investigation. On a remote host, use Tailscale's **Run unattended** option so it connects before anyone signs in. The standalone Lenses start on demand through their local clients.

## Schedule updates and verify a reboot

In **Settings → Windows Update → Advanced options → Active hours**, choose a manual interval that covers normal household use. Schedule required restarts during a quiet period. [Microsoft's active-hours instructions](https://support.microsoft.com/en-us/windows/deployment/updates-lifecycle/keep-your-pc-up-to-date-with-active-hours).

1. During a maintenance window, restart Windows. Before signing into the host, check the public `/healthz` from a separate device. Then make one authorized read-only MCP request.
2. Sign in and confirm the services are running. If the local `http://127.0.0.1:5180/healthz` works and the public check fails, follow the [Funnel troubleshooting steps](operations.md#7-when-something-breaks).
3. On a staging host, exercise service recovery after an unexpected Gateway process exit. Confirm the service restarts and its health check recovers. A normal service stop does not exercise failure recovery.
4. Review scheduled jobs after the reboot. The backup task can start after a missed run once its configured Windows account is signed in. Check that the next scheduled backup succeeds.
