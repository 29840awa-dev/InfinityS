#requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Release)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$releaseDir = (Resolve-Path -LiteralPath $Release).Path
$checks = Get-Content -LiteralPath (Join-Path $releaseDir 'SHA256SUMS.txt') -Encoding ascii
if ($checks.Count -ne 4) { throw 'Expected exactly four release assets' }
foreach ($line in $checks) {
    if ($line -notmatch '^([0-9a-f]{64})  (InfinityS-[a-z0-9.-]+\.(exe|zip))$') { throw 'Unexpected release filename' }
    $hash = $Matches[1]; $file = Join-Path $releaseDir $Matches[2]
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $hash) { throw "Digest mismatch: $file" }
    if ($file.EndsWith('-setup.exe')) { $setup = $file; $setupHash = $hash }
    if ($file.EndsWith('-portable.zip')) { $portable = $file }
}
& "$PSScriptRoot/../packaging/install.ps1" -Setup $setup -Sha256 $setupHash -VerifyOnly
try {
    & "$PSScriptRoot/../packaging/install.ps1" -Setup $setup -Sha256 ("0" * 64) -VerifyOnly
    throw "Invalid digest accepted"
} catch {
    if ($_.Exception.Message -notlike "SHA-256 mismatch*") { throw }
}
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("InfinityS-QA-" + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $tmp
$dir = Join-Path $tmp 'test install'
$params = "/S /NOINTEGRATION /D=$dir"
function Invoke-Setup([string]$Path, [string]$Arguments, [int]$Expected = 0) {
    $p = Start-Process -FilePath $Path -ArgumentList $Arguments -PassThru -Wait
    if ($p.ExitCode -ne $Expected) { throw "Expected $Expected; actual $($p.ExitCode)" }
}
function Verify([string]$Base) {
    $json = Get-Content "$Base/InfinityS.manifest.json" -Raw -Encoding utf8 | ConvertFrom-Json
    foreach ($file in $json.files.PSObject.Properties) {
        if ((Get-FileHash -LiteralPath (Join-Path $Base $file.Name) -Algorithm SHA256).Hash -ne $file.Value) {
            throw "Payload mismatch: $($file.Name)"
        }
    }
    return (Get-FileHash -LiteralPath "$Base/InfinityS.manifest.json").Hash
}
try {
    Expand-Archive -LiteralPath $portable -DestinationPath "$tmp/portable"
    $expected = Verify "$tmp/portable/InfinityS"
    $null = New-Item -ItemType Directory -Path $dir
    Set-Content -LiteralPath "$dir/v2rayN.exe" -Value "foreign-client"
    Invoke-Setup $setup $params 80
    if ((Get-Content -LiteralPath "$dir/v2rayN.exe") -ne "foreign-client") { throw "Overwrote existing client" }
    Remove-Item -LiteralPath "$dir/v2rayN.exe"
    Invoke-Setup $setup $params
    if ((Verify $dir) -ne $expected) { throw "Installer differs from portable" }
    $lock = [IO.File]::Open("$dir/v2rayN.exe", "Open", "Read", "Read")
    try { Invoke-Setup $setup $params 32 } finally { $lock.Dispose() }
    foreach ($folder in "plusData", "guiConfigs") {
        $null = New-Item -ItemType Directory -Path "$dir/$folder"
        Set-Content -LiteralPath "$dir/$folder/sentinel" -Value "synthetic-data"
    }
    Remove-Item -LiteralPath "$dir/bin/xray/xray.exe"
    Invoke-Setup $setup $params
    if ((Verify $dir) -ne $expected) { throw "Repair failed" }
    Invoke-Setup "$dir/Uninstall.exe" "/S"
    foreach ($folder in "plusData", "guiConfigs") {
        if ((Get-Content -LiteralPath "$dir/$folder/sentinel") -ne "synthetic-data") { throw "User data overwritten" }
    }
    $left = @(Get-ChildItem -LiteralPath $dir -Recurse -File -Force | Where-Object Name -ne "sentinel")
    if ($left.Count) { throw "Unexpected remaining files: $($left.Name -join ', ')" }
    Write-Output "PASS: hashes, portable parity, conflict guard, install, lock, repair, uninstall and synthetic data retention"
} finally {
    Remove-Item -LiteralPath $tmp -Force -Recurse
}
