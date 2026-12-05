# Builds the release zip + SHA256SUMS.txt in .\release (does not publish anything).
$ErrorActionPreference = 'Stop'
$src = Split-Path -Parent $MyInvocation.MyCommand.Path
$ver = ([xml](Get-Content (Join-Path $src 'PCCenter.csproj'))).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$stage = Join-Path $src 'release\stage'
$rel = Join-Path $src 'release'
Remove-Item $rel -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $stage | Out-Null
dotnet publish (Join-Path $src 'PCCenter.csproj') -c Release -o $stage --nologo | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }
$zip = Join-Path $rel "PCCenter-$ver.zip"
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
$h = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
"$h  PCCenter-$ver.zip" | Set-Content (Join-Path $rel 'SHA256SUMS.txt') -Encoding ascii
Remove-Item $stage -Recurse -Force
"Built $zip`nSHA256 $h"
