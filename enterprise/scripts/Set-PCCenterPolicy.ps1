# Writes PC Center organisation policy to HKLM\SOFTWARE\Policies\PCCenter (needs admin / SYSTEM).
# Works from Intune (platform script), JumpCloud (Command) or a GPO startup script.
# 1 = block/force, 0 = allow, parameter omitted = leave as it is.
param(
  [int]$DisableApi, [int]$ApiReadOnly, [int]$DisableWidget, [int]$DisableUpdateCheck,
  [int]$DisableOutbound, [int]$DisableElevation, [int]$DisableSettingsExport
)
$key = 'HKLM:\SOFTWARE\Policies\PCCenter'
if (-not (Test-Path $key)) { New-Item -Path $key -Force | Out-Null }
foreach ($n in 'DisableApi','ApiReadOnly','DisableWidget','DisableUpdateCheck','DisableOutbound','DisableElevation','DisableSettingsExport') {
  if ($PSBoundParameters.ContainsKey($n)) {
    Set-ItemProperty -Path $key -Name $n -Value ([int]$PSBoundParameters[$n]) -Type DWord
    "$n = $($PSBoundParameters[$n])"
  }
}
