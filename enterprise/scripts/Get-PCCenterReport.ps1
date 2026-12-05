# Inventory/health JSON for Intune proactive remediation, custom compliance or a JumpCloud command.
# The output contains no secrets (no tokens, passwords or command lines).
$exe = Join-Path $env:LOCALAPPDATA 'Programs\PCCenter\PCCenter.exe'
if (-not (Test-Path $exe)) { '{"installed":false}'; exit 1 }
& $exe --report | Out-String
