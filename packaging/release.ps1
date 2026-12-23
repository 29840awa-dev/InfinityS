#requires -Version 7.2
[CmdletBinding()]
param([string]$Cache, [switch]$Offline, [string]$UpstreamArchive)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (!$Cache) { $Cache = Join-Path $root 'artifacts/downloads' }
$Cache = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Cache)
$argsPack = @()
if ($Offline) { $argsPack += "--offline" }
& "$root/build.ps1" -Offline:$Offline -UpstreamArchive $UpstreamArchive | Tee-Object -Variable build | Out-Host
& python -X utf8 "$PSScriptRoot/pack.py" $build[-1] $Cache @argsPack
if ($LASTEXITCODE) { throw "Release assembly failed; do not use partial output" }
