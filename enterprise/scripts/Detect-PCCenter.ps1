# Intune Win32 app detection rule / JumpCloud check. Exit 0 with the version on stdout = installed.
$exe = Join-Path $env:LOCALAPPDATA 'Programs\PCCenter\PCCenter.exe'
if (Test-Path $exe) { (Get-Item $exe).VersionInfo.ProductVersion; exit 0 } else { exit 1 }
