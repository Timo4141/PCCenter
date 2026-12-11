# PC Center - User Manual

PC Center is a single Windows tool that watches your PC, helps you clean and maintain it, and explains in plain language what is going on (for example why a game or an app crashed). It is free for everyone, companies included.

- [Getting started](#getting-started)
- [Tabs](#tabs)
- [Elevated permissions (admin actions)](#elevated-permissions-admin-actions)
- [Updates in detail](#updates-in-detail)
- [Connecting AI tools and monitoring systems](#connecting-ai-tools-and-monitoring-systems)
- [Safety and privacy](#safety-and-privacy)
- [Troubleshooting](#troubleshooting)
- [For IT teams](#for-it-teams)

---

## Getting started

**Requirements:** Windows 10 or 11 and the .NET 9 Desktop Runtime.

**Install:** download `PCCenter-<version>.zip` from the [Releases page](https://github.com/Timo4141/PCCenter/releases), extract it and run `PCCenter.exe`. Building from source: clone the repository and run `.\install.ps1`.

**Per-user, no admin:** the app installs and runs as you. It never runs as administrator. When an action needs admin rights, a Windows (UAC) prompt appears and only a small helper is elevated (see below).

**Tray icon:** PC Center lives in the system tray. The icon shows whether elevated permissions are active. Closing the main window keeps monitoring running; use the tray menu to exit.

**Start with Windows:** *Settings -> Start with Windows*.

---

## Tabs

### Overview
Live CPU, GPU, memory and disk load, plus a security summary: Secure Boot, TPM, BitLocker, Defender and Firewall. Use the **24 hours / 7 days** buttons to see load history. Useful for answering "was my PC under heavy load when it crashed?".

### Hardware
Hardware details and sensors. Basic readings work without admin rights. Temperatures, fans, power and motherboard sensors need the optional read-only sensor driver: turn on **Advanced hardware sensors** in the Advanced tab.

### Disks
Per-disk information and capacity.

### Cleanup
Nothing is deleted until you click and confirm.

- **Temp files:** click **Scan**, tick the categories you want (user temp, Windows temp, thumbnail cache, INetCache, crash reports), then **Clean selected**. Files younger than one hour are skipped. Deletion is permanent (not the Recycle Bin).
  *Windows temporary files* needs administrator rights to even be scanned. Without them the row says so; start elevated permissions with the "Clean C:\Windows\Temp" capability (Advanced tab) and use **Clean Windows Temp** there.
- **Large files:** set a minimum size in MB, click **Scan large files**, filter by Video / Images / Office & PDF / System (view only) / Other. **Delete to Recycle Bin** moves selected files to the Recycle Bin. System files are view-only.
- **Registry cleanup:** **Scan registry** lists entries that point to files that no longer exist. Review them, then **Delete selected (with backup)**. A `.reg` backup is written before every deletion. **Open backups folder** shows them and **Restore from backup...** puts entries back. Entries for Windows system apps are never listed.

### Startup
Lists programs that start with Windows. Enable, disable or delete items. Changes to *all users* entries need elevated permissions ("Startup management for all users"). **Or browse with File Explorer...** lets you add a program manually.

### Network
Sub-tabs:

- **Speed:** **Speed test** measures download/upload; **Quick connection check** tests basic connectivity.
- **Monitoring:** continuous ping/latency graphs so you can see drops and spikes over time.
- **Scan:** **Scan now** finds devices on your local network; **Monitor** keeps watching chosen hosts.
- **Tools:** check for PuTTY, install it, enable Windows Telnet, and saved shortcuts for SSH, Telnet and serial connections (**Connect**, **Save**).
- **Net advanced:** change an adapter's IP settings (DHCP or manual) with a safety net. After **Apply** you have 60 seconds to press **All good, keep**. If you do nothing, or lose connection, the previous settings are restored automatically. **Revert now** restores immediately. Also shows active TCP connections grouped by program (refreshes every 5 seconds). Needs one UAC approval.

### Updates
Scans Windows Update and winget apps once a day (or **Scan now**) and explains each item in plain language. See [Updates in detail](#updates-in-detail).

### Logs
Helps answer "why did it crash?".

- **Summarize events** turns Windows event logs into a readable summary.
- **Proactive check** records while you work, so a crash is captured with context.
- **Show crashed programs** lists recent application crashes; you can also pick a program yourself.
- **To Claude / AI (copy to clipboard)** prepares a redacted summary you can paste into an AI chat. Passwords, tokens and the Security log are never included.
- Send the summary by **Classic Outlook**, **Gmail (browser)** or **New Outlook / other**. The app never sends anything by itself; it only opens your mail client with a draft.
- **Export log bundle (zip)** creates a file for support. Secrets are removed.

### Settings
**Start with Windows** and **About PC Center** (what the tool does, support link).

### Advanced
Elevated permissions, sensors, self-update, desktop widget, local API and integrations, settings export/import, restore points. See the next sections.

---

## Elevated permissions (admin actions)

The main window never runs as administrator. For actions that need it, PC Center starts a helper (one UAC prompt) that accepts only a fixed list of commands, only from the app, and exits when its time runs out (5-480 minutes, you choose).

Capabilities you can approve (Advanced tab):

| Capability | What it allows |
|---|---|
| Startup management for all users | Enable, disable, delete system-wide startup items |
| Create a restore point | Windows restore points |
| Clean C:\Windows\Temp | Delete old files there (older than 1 hour) |
| Advanced hardware sensors | CPU temperature, fans, power, motherboard, disks |
| Install and uninstall updates | Updates tab installs and removal of old app versions |

Registry cleanup and Network changes ask for their own approval when you use them.

- **Elevate permissions** starts only the capabilities you ticked.
- **SUPER POWER (all)** enables everything for the chosen time. The window gets a red frame so you cannot forget.
- **Revoke permissions** ends the helper at once. It also ends by itself on expiry or when you close the app.
- A banner at the top shows what is active and the time left.

**Restore points** (Advanced tab): **Create restore point**, **Refresh restore point list**, **Open Windows System Restore**, and **Restore** / **Delete** per point. Restoring restarts the computer, so save your work first. Windows allows only one new restore point per 24 hours, and System Protection must be on for drive C:.

---

## Updates in detail

1. **Scan now** (or the daily scan). Items are Windows updates and winget app updates.
2. Each row has a plain-language recommendation. Tick the ones you want, or **Select all** / **Clear all**.
3. **Install selected now**, or **Schedule installation...** for a time you choose (**Cancel scheduled installation** removes it). **Open Windows Update** opens the Windows page.
4. **Create a restore point before installing** is on by default; it protects you if an update goes wrong.
5. After installing, PC Center **verifies** the result. If it detects a problem and **Offer to roll back updates if a problem is found** is on, it offers to undo. Rollback is available for 7 days.
6. **Restart advisor:** when a restart is needed, it recommends a sensible time depending on whether this is a laptop, a desktop or a server. You can **Restart now**, **Schedule restart for a time...**, **Snooze 1 hour**, or **Remind me at...**. A colored dot shows how long the PC has been running against the recommended interval (also on the Overview tab): green is fine, orange is close to the recommended time or an update is waiting, and a blinking red dot means the recommended time has passed. When a restart is scheduled, the assistant says so and does not ask again; pending updates finish with that restart. If the scheduled time passes and the PC did not restart, PC Center tells you (and tries once more with a 60 second warning if it is within 30 minutes).
7. **Old versions left behind:** if winget shows the same app installed in several versions, the older ones appear as **Uninstall old version**. Runtimes, drivers and system components are never offered.
8. **History** shows what was installed and when.

The scan shows a percentage while it runs (Windows Update, then winget, then leftovers).

---

## Connecting AI tools and monitoring systems

All of this is off by default and is configured in the Advanced tab.

**Local API (for AI tools):**
- Tick **Enable API (read information)**. It listens only on `127.0.0.1` (not reachable from the network), every request needs a secret token, and requests from browsers are rejected.
- **Show** / **Copy token**, **Create new token**, or **Set my own token**. **Who is connected to the API** shows recent callers.
- **Copy connection instructions (without token)** gives you text to paste into an AI tool; it contains the address and example but never the token.
- By default the API is read-only. The extra option **Also allow actions** permits only opening a tab and showing or hiding the widget. It cannot delete anything or use admin rights.
- Example:

```powershell
curl -H "Authorization: Bearer <TOKEN>" http://127.0.0.1:<port>/v1/status
```

**Monitoring integrations** (each on its own switch; **Save**, then **Send test now**):
- **MQTT** with auto-discovery in Home Assistant.
- **Webhook**: metrics sent to a URL every few minutes, signed with HMAC-SHA256 in the `X-PCCenter-Signature` header.
- **Syslog** (RFC 5424, UDP by default or TCP) every few minutes and whenever a warning appears.
- **Prometheus-style `/metrics`** endpoint (requires the API to be enabled; uses the same token as Bearer).

**Desktop widget:** **Show widget** displays a small always-visible monitor; **Expanded view** adds graphs, average and peak.

**Settings:** **Export settings** / **Import settings** move your configuration between PCs. Secrets are never exported.

---

## Safety and privacy

- Scans are read-only. Nothing is installed or deleted without your click.
- Secrets (tokens, passwords) are stored with Windows DPAPI and are never part of any export or log bundle.
- Nothing is sent anywhere automatically. Mail and AI features only prepare content for you to send.
- Self-update downloads only from this repository's GitHub releases and checks a SHA-256 checksum. This protects against corrupted downloads, not against a compromised GitHub account.
- Per-user installs have a known limit: other software running as you could replace the installed files. Avoid running untrusted software as the same user.
- Report vulnerabilities privately through GitHub Security Advisories.

---

## Troubleshooting

| Problem | What to do |
|---|---|
| Windows temporary files "needs administrator rights" | Start elevated permissions with "Clean C:\Windows\Temp" in the Advanced tab |
| Temperatures / fans missing in Hardware | Enable **Advanced hardware sensors** (Advanced tab) |
| Update install fails | Close PC Center, run the install again; make sure no elevated helper is still running |
| Changed IP and lost the connection | Wait 60 seconds; settings revert automatically, or press **Revert now** |
| Restore point not created | Windows allows one per 24 hours; also check System Protection is on for C: |
| Registry entry deleted by mistake | Cleanup -> **Restore from backup...** |
| API call returns 401 | Wrong or missing token; copy it again from Advanced |
| Group Policy locks a feature | Your organization disabled it; see below |

---

## For IT teams

Group Policy templates and a reporting script are in the [`enterprise/`](enterprise/README.md) folder. Policies can, for example, disable elevation. The reporting script runs in the user context only.

---

## Support

PC Center is free (MIT license). If it helps you or your organization, a coffee is very welcome: [buymeacoffee.com/timo4141](https://buymeacoffee.com/timo4141).
