<#
.SYNOPSIS
    Decision 0085: packs Aloe.CommonLib, Aloe.CompilerLib and Aloe.RuntimeLib (Release) as versioned NuGet packages
    in a local folder and writes the SHA-256 list of the packages, for embedding hosts that pin the Aloe build.
.EXAMPLE
    ./scripts/Pack-EmbeddingPackages.ps1 -Version 0.1.0-embed.1
#>
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$OutputDirectory = (Join-Path (Split-Path $PSScriptRoot -Parent) '.local\nuget')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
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
$lines
Write-Output "SHA-256 list: $list"
