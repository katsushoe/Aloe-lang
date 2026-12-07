<#
.SYNOPSIS
    Decision 0085: checks the embedding packages made by Pack-EmbeddingPackages.ps1 the way a host would use them.
.DESCRIPTION
    1. Checks the package files against SHA256SUMS-<version>.txt.
    2. Copies scripts/embedding-consumer into a new empty folder outside the repository, with a nuget.config that
       lists only the package folder and an isolated global packages folder, so nothing comes from this checkout,
       E:\Aloe or the user's package cache.
    3. Restores, builds (warnings as errors) and runs the sample for net8.0 and net10.0. The sample compiles Aloe
       source with extern static methods, loads it with AloeHost and calls update(dt) for 120 frames.
.EXAMPLE
    ./scripts/Test-EmbeddingPackages.ps1 -Version 0.1.0-embed.2
#>
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$PackageDirectory = (Join-Path (Split-Path $PSScriptRoot -Parent) '.local\nuget'),
    [string]$WorkDirectory = (Join-Path ([System.IO.Path]::GetTempPath()) "aloe-embedding-check-$([guid]::NewGuid().ToString('N'))"),
    [switch]$KeepWorkDirectory
)
$ErrorActionPreference = 'Stop'
$PackageDirectory = (Resolve-Path $PackageDirectory).Path
$sums = Join-Path $PackageDirectory "SHA256SUMS-$Version.txt"
if (-not (Test-Path $sums)) { throw "SHA-256 list not found: $sums" }
foreach ($line in Get-Content $sums | Where-Object { $_.Trim() }) {
    $hash, $name = $line -split '\s+', 2
    $actual = (Get-FileHash (Join-Path $PackageDirectory $name) -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $hash) { throw "SHA-256 mismatch: $name" }
    Write-Output "PASS sha256 $name"
}
New-Item -ItemType Directory -Path $WorkDirectory | Out-Null
try {
    $template = Join-Path $PSScriptRoot 'embedding-consumer'
    (Get-Content (Join-Path $template 'Consumer.csproj.template') -Raw).Replace('@VERSION@', $Version) |
        Set-Content (Join-Path $WorkDirectory 'Consumer.csproj') -Encoding utf8
    Copy-Item (Join-Path $template 'Program.cs') $WorkDirectory
    $cache = Join-Path $WorkDirectory 'packages'
    @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <config><add key="globalPackagesFolder" value="$cache" /></config>
  <packageSources><clear /><add key="aloe-embedding" value="$PackageDirectory" /></packageSources>
</configuration>
"@ | Set-Content (Join-Path $WorkDirectory 'nuget.config') -Encoding utf8
    # Block Directory.Build.* files above the temporary folder.
    '<Project />' | Set-Content (Join-Path $WorkDirectory 'Directory.Build.props') -Encoding utf8
    '<Project />' | Set-Content (Join-Path $WorkDirectory 'Directory.Build.targets') -Encoding utf8
    $project = Join-Path $WorkDirectory 'Consumer.csproj'
    dotnet restore $project --configfile (Join-Path $WorkDirectory 'nuget.config') --nologo
    if ($LASTEXITCODE -ne 0) { throw 'restore failed' }
    dotnet build $project -c Release --no-restore --nologo
    if ($LASTEXITCODE -ne 0) { throw 'build failed' }
    foreach ($framework in 'net8.0', 'net10.0') {
        Write-Output "== $framework"
        dotnet run --project $project -c Release -f $framework --no-build
        if ($LASTEXITCODE -ne 0) { throw "sample failed on $framework" }
    }
    $restored = Get-ChildItem $cache -Directory | ForEach-Object { $_.Name }
    Write-Output "Restored packages: $($restored -join ', ')"
    Write-Output 'All checks passed.'
}
finally {
    if ($KeepWorkDirectory) { Write-Output "Work directory kept: $WorkDirectory" } else { Remove-Item -Recurse -Force $WorkDirectory }
}
