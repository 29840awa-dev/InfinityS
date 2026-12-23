#requires -Version 7.2
[CmdletBinding()]
param([switch]$Offline, [string]$UpstreamArchive, [switch]$IntroFrames)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne "X64") { throw "Requires Windows x64" }
if ($UpstreamArchive) { $UpstreamArchive = (Resolve-Path -LiteralPath $UpstreamArchive).Path }
Push-Location -LiteralPath $PSScriptRoot
try {
    if ($UpstreamArchive) {
        & python ./Checks/compare_upstream.py $UpstreamArchive
        if ($LASTEXITCODE) { throw "Upstream verification failed" }
    }
    if ($env:VSCMD_ARG_TGT_ARCH -ne "x64" -or -not (Get-Command cl.exe -ErrorAction SilentlyContinue)) {
        $locator = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio/Installer/vswhere.exe"
        $vs = & $locator -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if (-not $vs) { throw "Install the Visual Studio Desktop development with C++ workload and a Windows SDK." }
        Import-Module (Join-Path $vs "Common7/Tools/Microsoft.VisualStudio.DevShell.dll")
        Enter-VsDevShell -VsInstallPath $vs -SkipAutomaticLocation -DevCmdArguments "-arch=x64 -host_arch=x64" | Out-Null
    }
    $out = Join-Path $PSScriptRoot ("artifacts/" + (Get-Date -Format "yyyyMMdd-HHmmss-fff"))
    $null = New-Item -ItemType Directory -Path $out
    $native = Join-Path $out "native"
    $publish = Join-Path $out "client"
    & ./Traffic/Build.cmd $native
    if ($LASTEXITCODE) { throw "Native helper build or offline tests failed" }
    $flags = @("-c", "Release", "--nologo", "-r", "win-x64", "--self-contained", "true",
        "-p:InfinityRuntime=10.0.16", "-p:PathMap=$PSScriptRoot=/_/src",
        "-p:EnableSourceLink=false", "-p:DebugType=None", "-p:DebugSymbols=false",
        "-p:IncludeSourceRevisionInInformationalVersion=false")
    if ($Offline) {
        $cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME ".nuget/packages" }
        if (-not (Test-Path -LiteralPath $cache)) { throw "NuGet package cache is missing" }
        $flags += @("-p:RestoreSources=$cache", "-p:NuGetAudit=false")
    }
    & dotnet build ./Checks/InfinityS.Checks.csproj @flags
    if ($LASTEXITCODE) { throw "Test build failed" }
    $tests = "./Checks/bin/Release/net10.0-windows10.0.19041.0/win-x64"
    Copy-Item -LiteralPath "$native/TrafficChecks.exe" -Destination $tests -Force
    $checkArgs = @("$out/preview", "--helper")
    if ($IntroFrames) { $checkArgs += "--frames" }
    & "$tests/InfinityS.Checks.exe" @checkArgs
    if ($LASTEXITCODE) { throw "Offline regression failed" }
    foreach ($project in "v2rayN", "AmazTool") {
        & dotnet publish "./upstream/v2rayN/$project/$project.csproj" @flags -o $publish
        if ($LASTEXITCODE) { throw "Publishing $project failed" }
    }
    Copy-Item -LiteralPath "$native/TrafficGuard.exe", "LICENSE", "NOTICE.md", "使用说明.md", "功能核对.md" -Destination $publish
    foreach ($file in "v2rayN.exe", "AmazTool.exe", "TrafficGuard.exe", "libSkiaSharp.dll", "e_sqlite3.dll") {
        if (-not (Test-Path -LiteralPath "$publish/$file" -PathType Leaf)) { throw "Missing $file" }
    }
    Write-Host "Client: $publish"
    Write-Host "Offline previews: $out/preview"
    Write-Host "Self-contained client only. Use packaging/release.ps1 for cores, rules and setup. The client was not started."
    $out
} finally {
    Pop-Location
}
