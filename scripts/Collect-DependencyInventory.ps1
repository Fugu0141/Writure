#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AssetsFile,
    [Parameter(Mandatory)][string]$Destination,
    [string]$RuntimeIdentifier = 'win-x64'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$assets = Get-Content -LiteralPath $AssetsFile -Raw | ConvertFrom-Json -AsHashtable
$targets = @($assets.targets.Keys | Where-Object { $_.EndsWith("/$RuntimeIdentifier", [StringComparison]::OrdinalIgnoreCase) })
if ($targets.Count -ne 1) { throw "Expected exactly one restored target for $RuntimeIdentifier." }
$target = $assets.targets[$targets[0]]
$destinationPath = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $destinationPath) { throw 'Inventory output already exists.' }
[IO.Directory]::CreateDirectory($destinationPath) | Out-Null

$entries = foreach ($key in ($target.Keys | Sort-Object)) {
    $library = $assets.libraries[$key]
    if ($null -eq $library -or $library.type -ne 'package') { continue }
    $id, $version = $key.Split('/', 2)
    $roots = @($assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $library.path })
    $package = $roots | Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
    if (-not $package) { throw "Restored package unavailable: $key" }
    $nuspec = @(Get-ChildItem -LiteralPath $package -File -Filter '*.nuspec')
    if ($nuspec.Count -ne 1) { throw "Missing or ambiguous nuspec: $key" }
    [xml]$xml = Get-Content -LiteralPath $nuspec[0].FullName -Raw
    $metadata = $xml.SelectSingleNode("/*[local-name()='package']/*[local-name()='metadata']")
    if ($null -eq $metadata) { throw "Invalid nuspec: $key" }
    $license = $metadata.SelectSingleNode("*[local-name()='license']")
    $legacy = $metadata.SelectSingleNode("*[local-name()='licenseUrl']")
    $projectUrl = $metadata.SelectSingleNode("*[local-name()='projectUrl']")
    $licenseType = if ($license) { $license.GetAttribute('type') } else { 'unspecified' }
    $licenseValue = if ($license) { $license.InnerText } else { $null }
    $copied = [System.Collections.Generic.List[string]]::new()
    # Collect original notice texts, including declared license files with
    # nonstandard names. Preserve relative paths to avoid name collisions.
    $files = @(Get-ChildItem -LiteralPath $package -Recurse -File | Where-Object {
        $_.Name -match '^(licen[cs]e|copying|notice|third[-_ ]?party|copyright|legal|patents)([._ -]|$)'
    })
    if ($licenseType -eq 'file') {
        $declared = [IO.Path]::GetFullPath((Join-Path $package $licenseValue))
        $relative = [IO.Path]::GetRelativePath($package, $declared)
        if ([IO.Path]::IsPathRooted($relative) -or $relative -eq '..' -or $relative.StartsWith('..' + [IO.Path]::DirectorySeparatorChar)) {
            throw "Invalid license path: $key"
        }
        if (Test-Path -LiteralPath $declared -PathType Leaf) { $files += Get-Item -LiteralPath $declared }
    }
    foreach ($file in ($files | Sort-Object FullName -Unique)) {
        $relative = [IO.Path]::GetRelativePath($package, $file.FullName)
        $output = Join-Path $destinationPath (Join-Path (Join-Path $id $version) $relative)
        [IO.Directory]::CreateDirectory((Split-Path $output)) | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $output
        $copied.Add([IO.Path]::GetRelativePath($destinationPath, $output))
    }
    [ordered]@{
        id = $id; version = $version
        licenseType = $licenseType; license = $licenseValue
        legacyLicenseUrl = if ($legacy) { $legacy.InnerText } else { $null }
        projectUrl = if ($projectUrl) { $projectUrl.InnerText } else { $null }
        noticeFiles = @($copied.ToArray())
        reviewRequired = $true
    }
}
[ordered]@{
    schemaVersion = 1
    target = $targets[0]
    scope = 'Resolved NuGet packages for restored target; may include build-only packages. Not a complete binary SBOM.'
    reviewRequired = $true
    packages = @($entries)
} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $destinationPath 'inventory.json') -Encoding utf8
Write-Host "Collected $(@($entries).Count) resolved packages for $RuntimeIdentifier."
