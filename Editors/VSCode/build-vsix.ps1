# Builds the VS Code extension package (.vsix) from the files in this folder. No npm or vsce is needed.
# Usage: pwsh -File build-vsix.ps1 [-OutputDirectory <folder>]
[CmdletBinding()]
param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'bin'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression

$package = Get-Content -Raw -Encoding UTF8 (Join-Path $PSScriptRoot 'package.json') | ConvertFrom-Json
$files = 'package.json', 'extension.js', 'language-configuration.json', 'syntaxes/aloe.tmLanguage.json', 'README.md', 'README-ja.md'

$manifest = @"
<?xml version="1.0" encoding="utf-8"?>
<PackageManifest Version="2.0.0" xmlns="http://schemas.microsoft.com/developer/vsx-schema/2011">
  <Metadata>
    <Identity Language="en-US" Id="$($package.name)" Version="$($package.version)" Publisher="$($package.publisher)" />
    <DisplayName>$($package.displayName)</DisplayName>
    <Description xml:space="preserve">$($package.description)</Description>
    <Categories>$($package.categories -join ',')</Categories>
    <Properties>
      <Property Id="Microsoft.VisualStudio.Code.Engine" Value="$($package.engines.vscode)" />
    </Properties>
  </Metadata>
  <Installation><InstallationTarget Id="Microsoft.VisualStudio.Code" /></Installation>
  <Dependencies />
  <Assets>
    <Asset Type="Microsoft.VisualStudio.Code.Manifest" Path="extension/package.json" Addressable="true" />
    <Asset Type="Microsoft.VisualStudio.Services.Content.Details" Path="extension/README.md" Addressable="true" />
  </Assets>
</PackageManifest>
"@

$contentTypes = @'
<?xml version="1.0" encoding="utf-8"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension="js" ContentType="application/javascript" />
  <Default Extension="json" ContentType="application/json" />
  <Default Extension="md" ContentType="text/markdown" />
  <Default Extension="vsixmanifest" ContentType="text/xml" />
</Types>
'@

function Add-Entry([IO.Compression.ZipArchive]$Archive, [string]$Name, [byte[]]$Bytes) {
    $stream = $Archive.CreateEntry($Name).Open()
    try { $stream.Write($Bytes, 0, $Bytes.Length) } finally { $stream.Dispose() }
}

$null = New-Item -ItemType Directory -Force $OutputDirectory
$output = Join-Path (Resolve-Path $OutputDirectory).ProviderPath "$($package.name)-$($package.version).vsix"
$archive = [IO.Compression.ZipArchive]::new([IO.File]::Create($output), [IO.Compression.ZipArchiveMode]::Create)
try {
    Add-Entry $archive 'extension.vsixmanifest' ([Text.Encoding]::UTF8.GetBytes($manifest))
    Add-Entry $archive '[Content_Types].xml' ([Text.Encoding]::UTF8.GetBytes($contentTypes))
    foreach ($file in $files) {
        Add-Entry $archive "extension/$file" ([IO.File]::ReadAllBytes((Join-Path $PSScriptRoot $file)))
    }
}
finally { $archive.Dispose() }
Write-Output $output
