<#
.SYNOPSIS
    Decision 0085: packs Aloe.CommonLib, Aloe.CompilerLib and Aloe.RuntimeLib (Release) as versioned NuGet packages
    in a local folder and writes the SHA-256 list of the packages, for embedding hosts that pin the Aloe build.
    The packages must be built from a committed source: the script refuses a working tree with changes (unless
    -AllowDirty) and records the full commit in PACKAGE-INFO-<version>.txt and in each .nuspec.
    Check the result with ./scripts/Test-EmbeddingPackages.ps1 -Version <version>.
    Versions and compatibility: PACKAGES.md (Embedding packages).
.EXAMPLE
    ./scripts/Pack-EmbeddingPackages.ps1 -Version 0.1.0-embed.1
#>
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$OutputDirectory = (Join-Path (Split-Path $PSScriptRoot -Parent) '.local\nuget'),
    [switch]$AllowDirty
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$changes = git -C $root status --porcelain
if ($LASTEXITCODE -ne 0) { throw 'git status failed.' }
if ($changes -and -not $AllowDirty) { throw "The working tree has changes; commit them first so the packages match a commit (or pass -AllowDirty for a local test):`n$($changes -join "`n")" }
$commit = (git -C $root rev-parse HEAD).Trim()
$projects = 'CommonLib\CommonLib.csproj', 'CompilerLib\CompilerLib.csproj', 'RuntimeLib\RuntimeLib.csproj'
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
foreach ($project in $projects) {
    dotnet pack (Join-Path $root $project) -c Release -o $OutputDirectory "-p:PackageVersion=$Version" --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet pack failed: $project" }
}
$packages = 'Aloe.CommonLib', 'Aloe.CompilerLib', 'Aloe.RuntimeLib' | ForEach-Object {
    $path = Join-Path $OutputDirectory "$_.$Version.nupkg"
    if (-not (Test-Path $path)) { throw "Package not found: $path" }
    Get-Item $path
}
$lines = $packages | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name }
$list = Join-Path $OutputDirectory "SHA256SUMS-$Version.txt"
Set-Content -Path $list -Value $lines -Encoding utf8
$info = Join-Path $OutputDirectory "PACKAGE-INFO-$Version.txt"
$dirty = if ($changes) { 'yes (built with -AllowDirty; not for delivery)' } else { 'no' }
Set-Content -Path $info -Encoding utf8 -Value @(
    "Version: $Version",
    "Commit: $commit",
    "Uncommitted changes: $dirty",
    "Target frameworks: net8.0, net10.0",
    'License: MIT',
    "Built (UTC): $((Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'))"
)
$lines
Write-Output "SHA-256 list: $list"
Write-Output "Package info: $info"
