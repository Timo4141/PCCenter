# Publishes PC Center and installs it for the current user only (no admin needed).
# Installed to %LOCALAPPDATA%\Programs\PCCenter, with a Start Menu shortcut.
# Start with Windows is a checkbox inside the app itself.
$ErrorActionPreference = 'Stop'
$src = Split-Path -Parent $MyInvocation.MyCommand.Path
$dest = Join-Path $env:LOCALAPPDATA 'Programs\PCCenter'
$stage = Join-Path $src 'out'

Get-Process PCCenter -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

dotnet publish (Join-Path $src 'PCCenter.csproj') -c Release -o $stage --nologo | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }

New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item (Join-Path $stage '*') $dest -Recurse -Force

$lnk = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\PC Center.lnk'
$sh = New-Object -ComObject WScript.Shell
$s = $sh.CreateShortcut($lnk)
$s.TargetPath = Join-Path $dest 'PCCenter.exe'
$s.WorkingDirectory = $dest
$s.Save()

Start-Process (Join-Path $dest 'PCCenter.exe')
"Installed: $dest"
