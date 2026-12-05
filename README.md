# PC Center

A single Windows tool that keeps an eye on your PC and helps you maintain it: live monitoring, cleanup, startup control, network tools, and a safe Windows / app update manager. Dark UI, English, runs per-user (no admin needed for normal use).

## Features

- **Overview**: CPU, GPU, memory, disk, security status (Secure Boot, TPM, BitLocker, Defender, Firewall), 24h / 7d load history.
- **Hardware / Disks**: sensors (optional read-only driver), per-disk info.
- **Cleanup**: temp files, caches, large files, orphaned registry entries (with a `.reg` backup before every deletion and a restore button).
- **Startup**: list, enable and disable startup items.
- **Network**: speed test, ping monitor, LAN scan, SSH / Telnet / serial shortcuts, IP change with automatic 60-second revert, connections per program.
- **Updates**: daily scan of Windows Update and winget apps, plain-language recommendations, install now or scheduled, restore point first, verification afterwards, 7-day rollback, restart advisor (laptop / desktop / server aware).
- **Advanced**: optional elevated helper (one UAC prompt, fixed command set, auto-expires), local read-only API for AI tools (off by default, loopback only, token protected), desktop widget, settings export.

Full guide: [MANUAL.md](MANUAL.md).

## Safety model

- The main app never runs as administrator. Admin actions go through a small helper started on demand (UAC), which accepts only a fixed list of commands over a named pipe and exits when its time runs out.
- Nothing is installed or deleted without a click. Scans are read-only.
- Secrets (tokens, passwords) are stored with Windows DPAPI and are never included in log or settings exports.
- Self-update downloads only from this repository's GitHub releases and verifies a SHA-256 checksum.

## Install

Download `PCCenter-<version>.zip` from the Releases page, extract it, and run `PCCenter.exe`. Or build from source:

```powershell
git clone https://github.com/Timo4141/PCCenter.git
cd PCCenter
.\install.ps1
```

Requires Windows 10/11 and the .NET 9 Desktop Runtime (the SDK to build from source).

## Enterprise

Group Policy templates and a reporting script are in [`enterprise/`](enterprise/README.md).

## License

MIT, see [LICENSE](LICENSE).

## Security notes

- Update integrity is checked with a SHA-256 file published on the same GitHub release. It protects against corrupted downloads, not against a compromised release or GitHub account.
- The app installs per user (no admin). A process running as you can replace the installed files; this is the usual limit of per-user installs. Avoid running other untrusted software as the same user.
- Report vulnerabilities privately via GitHub Security Advisories, not public issues.

## Support

PC Center is free for everyone, companies included. If it helps you or your organization, a coffee is very welcome: [buymeacoffee.com/timo4141](https://buymeacoffee.com/timo4141).
