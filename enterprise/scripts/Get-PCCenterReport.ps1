# NOTE: user-context only. It runs the per-user install under %LOCALAPPDATA%. Do not run it as SYSTEM or any elevated account against a user profile
# (that user could swap the exe). Run it as the signed-in user, or point $exe to a protected install path.
# Inventory/health JSON for Intune proactive remediation, custom compliance or a JumpCloud command.
# The output contains no secrets (no tokens, passwords or command lines).
$exe = Join-Path $env:LOCALAPPDATA 'Programs\PCCenter\PCCenter.exe'
if (-not (Test-Path $exe)) { '{"installed":false}'; exit 1 }
& $exe --report | Out-String
