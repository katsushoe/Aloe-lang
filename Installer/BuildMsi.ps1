param(
    [string]$ProductVersion = '0.2.1',
    [string]$ProductCode = '',
    [string]$RuntimeFrameworkVersion = '10.0.16',
    [switch]$FrameworkDependent,
    [switch]$OfflineRestore,
    [switch]$SkipMsiValidation
)

$ErrorActionPreference = 'Stop'

if ($RuntimeFrameworkVersion -notmatch '^10\.0\.\d+$') {
    throw 'RuntimeFrameworkVersion must be a .NET 10 servicing version, for example 10.0.16.'
}

if ($ProductVersion -notmatch '^\d+\.\d+\.\d+$') {
    throw 'ProductVersion must have exactly three numeric fields, for example 0.1.0.'
}

if ([string]::IsNullOrWhiteSpace($ProductCode)) {
    # The released versions and their ProductCodes (decision 0020).
    $ProductCode = @{
        '0.1.0' = '{0FDC5E40-27FB-4891-997D-255CA29F47E6}'
        '0.2.0' = '{18533CB9-F301-40DA-9E76-9E9F2F142622}'
        '0.2.1' = '{929DD40B-E16A-4594-B7B2-7B324EF1508F}'
    }[$ProductVersion]
    if (-not $ProductCode) {
        throw 'ProductCode is required for a version without a recorded one; every major upgrade needs a new ProductCode.'
    }
}

$parsedProductCode = [Guid]::Empty
if (-not [Guid]::TryParse($ProductCode, [ref]$parsedProductCode)) {
    throw 'ProductCode must be a GUID.'
}

$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$payloadParent = Join-Path $repositoryRoot '.local\installer\staging'
$outputParent = Join-Path $repositoryRoot '.local\installer\out'
$nugetPackageCache = Join-Path $env:USERPROFILE '.nuget\packages'
$workRoot = Join-Path $payloadParent 'current'
$payloadRoot = Join-Path $workRoot 'payload'
$installRoot = Join-Path $workRoot 'install-root'
$stagingMarker = Join-Path $workRoot '.generated-by-buildmsi'

New-Item -ItemType Directory -Path $payloadParent -Force | Out-Null
if (Test-Path -LiteralPath $workRoot) {
    $resolvedStagingParent = (Resolve-Path $payloadParent).Path.TrimEnd('\') + '\'
    $resolvedWorkRoot = (Resolve-Path $workRoot).Path
    if (-not $resolvedWorkRoot.StartsWith($resolvedStagingParent, [StringComparison]::OrdinalIgnoreCase) -or
        -not (Test-Path -LiteralPath $stagingMarker -PathType Leaf) -or
        (Get-Content -Raw -LiteralPath $stagingMarker) -ne 'Aloe-lang generated installer staging data') {
        throw "Refusing to replace unrecognized staging data at '$workRoot'."
    }
    Remove-Item -LiteralPath $resolvedWorkRoot -Recurse -Force
}

New-Item -ItemType Directory -Path $payloadRoot -Force | Out-Null
New-Item -ItemType Directory -Path $outputParent -Force | Out-Null
Set-Content -LiteralPath $stagingMarker -Value 'Aloe-lang generated installer staging data' -NoNewline

try {
    $applications = @(
        @{ Name = 'AloeCli'; Project = 'AloeCli\AloeCli.csproj' },
        @{ Name = 'AloeVmHost'; Project = 'AloeVmHost\AloeVmHost.csproj' },
        @{ Name = 'Aloe2WasmHost'; Project = 'Aloe2WasmHost\Aloe2WasmHost.csproj' },
        @{ Name = 'AloeRepl.Native'; Project = 'AloeRepl.Native\AloeRepl.Native.csproj' },
        @{ Name = 'AloeSample'; Project = 'AloeSample\AloeSample.csproj' }
    )

    foreach ($application in $applications) {
        $destination = Join-Path $payloadRoot $application.Name
        $projectPath = Join-Path $repositoryRoot $application.Project
        $restoreArguments = @(
            'restore', $projectPath, '--runtime', 'win-x64',
            "-p:RuntimeFrameworkVersion=$RuntimeFrameworkVersion",
            "-p:AloeInstallRoot=$installRoot", '-p:NuGetAudit=false', '-m:1', '-nr:false'
        )
        if ($OfflineRestore) {
            $restoreArguments += @('--source', $nugetPackageCache)
        }
        & dotnet @restoreArguments
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet restore failed for $($application.Name) with exit code $LASTEXITCODE."
        }

        $publishArguments = @(
            'publish', $projectPath,
            '--configuration', 'Release',
            '--runtime', 'win-x64',
            '--output', $destination,
            '--no-restore',
            "-p:RuntimeFrameworkVersion=$RuntimeFrameworkVersion",
            "-p:AloeVersion=$ProductVersion",
            '-p:PublishTrimmed=false',
            '-p:DebugType=None',
            "-p:AloeInstallRoot=$installRoot",
            '-m:1', '-nr:false'
        )
        if ($FrameworkDependent) {
            $publishArguments += '-p:SelfContained=false'
        } else {
            $publishArguments += '-p:SelfContained=true'
        }

        & dotnet @publishArguments
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet publish failed for $($application.Name) with exit code $LASTEXITCODE."
        }

        $runtimeConfigs = @(Get-ChildItem -LiteralPath $destination -Filter '*.runtimeconfig.json' -File)
        if ($runtimeConfigs.Count -ne 1) {
            throw "Expected one runtime configuration for $($application.Name)."
        }
        $runtimeConfig = Get-Content -LiteralPath $runtimeConfigs[0].FullName -Raw | ConvertFrom-Json
        $frameworks = if ($FrameworkDependent) {
            @($runtimeConfig.runtimeOptions.framework)
        } else {
            @($runtimeConfig.runtimeOptions.includedFrameworks)
        }
        if (@($frameworks | Where-Object {
            $_.name -eq 'Microsoft.NETCore.App' -and $_.version -eq $RuntimeFrameworkVersion
        }).Count -ne 1) {
            throw "Published runtime version mismatch for $($application.Name)."
        }
    }

    # A self-contained payload redistributes the .NET runtime, so its license and third-party notices go along.
    if (-not $FrameworkDependent) {
        $runtimePack = Join-Path $nugetPackageCache "microsoft.netcore.app.runtime.win-x64\$RuntimeFrameworkVersion"
        $dotnetLicenses = Join-Path $payloadRoot 'licenses\dotnet'
        New-Item -ItemType Directory -Path $dotnetLicenses -Force | Out-Null
        foreach ($licenseName in @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')) {
            Copy-Item -LiteralPath (Join-Path $runtimePack $licenseName) -Destination $dotnetLicenses
        }
    }

    $payloadFiles = Get-ChildItem -LiteralPath $payloadRoot -File -Recurse
    if ($payloadFiles.Count -eq 0) {
        throw 'The publish step produced an empty payload.'
    }

    $installerProject = Join-Path $PSScriptRoot 'Aloe.Installer.wixproj'
    $installerRestoreArguments = @('restore', $installerProject, '-p:NuGetAudit=false', '-m:1', '-nr:false')
    if ($OfflineRestore) {
        $installerRestoreArguments += @('--source', $nugetPackageCache)
    }
    & dotnet @installerRestoreArguments
    if ($LASTEXITCODE -ne 0) {
        throw "WiX package restore failed with exit code $LASTEXITCODE."
    }

    $installerArguments = @(
        'build', $installerProject,
        '--configuration', 'Release',
        '--no-restore',
        "-p:ProductVersion=$ProductVersion",
        "-p:ProductCode=$ProductCode",
        "-p:PayloadRoot=$payloadRoot"
    )
    if ($SkipMsiValidation) {
        $installerArguments += '-p:SuppressValidation=true'
    }

    & dotnet @installerArguments
    if ($LASTEXITCODE -ne 0) {
        throw "WiX MSI build failed with exit code $LASTEXITCODE."
    }
}
finally {
    if ((Test-Path -LiteralPath $stagingMarker -PathType Leaf) -and
        (Get-Content -Raw -LiteralPath $stagingMarker) -eq 'Aloe-lang generated installer staging data') {
        $resolvedStagingParent = (Resolve-Path $payloadParent).Path.TrimEnd('\') + '\'
        $resolvedWorkRoot = (Resolve-Path $workRoot).Path
        if (-not $resolvedWorkRoot.StartsWith($resolvedStagingParent, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Refusing to remove staging data outside the installer staging directory.'
        }
        Remove-Item -LiteralPath $resolvedWorkRoot -Recurse -Force
    }
}
