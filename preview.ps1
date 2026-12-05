# Builds the current source into .\preview-out and runs it in preview mode.
# Preview mode never touches the installed copy: own single-instance lock, no tray icon,
# no autostart, mode buttons disabled. Close the window to exit. Use install.ps1 to replace the real app.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

Get-Process PCCenter -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -like "$PSScriptRoot\preview-out\*" } | Stop-Process -Force

dotnet publish -c Release -o preview-out | Out-Host
if ($LASTEXITCODE -ne 0) { throw "build failed" }

Start-Process "$PSScriptRoot\preview-out\PCCenter.exe" -ArgumentList '--preview'
