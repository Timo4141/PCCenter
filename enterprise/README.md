# PC Center in managed environments (AD / Intune / JumpCloud)

PC Center is managed from the outside; there is no cloud account to connect. Integration happens in four ways:

1. **Policy** (`HKLM\SOFTWARE\Policies\PCCenter`, DWORD, 1 = block/force). A policy always wins over the user setting and locks the control in the UI.
   - Group Policy: copy `PCCenter.admx` to `C:\Windows\PolicyDefinitions` and `en-US\PCCenter.adml` to `C:\Windows\PolicyDefinitions\en-US`.
   - Intune: use `scripts\Set-PCCenterPolicy.ps1` as a platform script, or ADMX ingestion with the same files.
   - JumpCloud: run `scripts\Set-PCCenterPolicy.ps1` as a Command (Windows, run as System), or use a Registry policy.
2. **Report**: `PCCenter.exe --report [file.json]` prints inventory/health JSON (version, OS, uptime, free space, startup counts, 7-day event summary, active policy). No tokens, passwords or command lines. `scripts\Get-PCCenterReport.ps1` wraps it for remediation and compliance scripts.
3. **Deployment**: `scripts\Detect-PCCenter.ps1` is a detection rule (Win32 app / JumpCloud). Install with `install.ps1` (per user).
4. **Outbound connectors** (optional, off by default, blocked by `DisableOutbound`): MQTT with Home Assistant discovery, signed webhook, syslog (RFC 5424) and a Prometheus `/metrics` endpoint on the local API. Only metrics are sent, never secrets.

| Value | Effect |
|---|---|
| DisableApi | the local AI API cannot be enabled |
| ApiReadOnly | API actions blocked |
| DisableWidget | desktop widget blocked |
| DisableUpdateCheck | no GitHub update checks |
| DisableOutbound | MQTT / webhook / syslog / Prometheus blocked |
| DisableElevation | elevated helper (SUPER POWER) blocked |
| DisableSettingsExport | settings export/import blocked |

> **Security note:** `Get-PCCenterReport.ps1` and `Detect-PCCenter.ps1` target the per-user install in `%LOCALAPPDATA%\Programs\PCCenter`. Run them in the user context only. Do not run them as SYSTEM against a user profile: that user can replace the exe. For SYSTEM-level use, deploy PC Center to a protected folder (for example Program Files) and edit the path in the script.
