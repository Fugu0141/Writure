#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../artifacts')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Run this script in PowerShell 7 on Windows.' }

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $repo 'src/Writure.Desktop/Writure.Desktop.csproj'
$output = [IO.Path]::GetFullPath($OutputDirectory)
[IO.Directory]::CreateDirectory($output) | Out-Null
$packageName = 'Writure-dev-win-x64'
$zip = Join-Path $output "$packageName.zip"
$checksum = "$zip.sha256"
$report = Join-Path $output "$packageName-smoke.json"
foreach ($path in @($zip, $checksum, $report)) {
    if (Test-Path -LiteralPath $path) { throw "Output already exists: $path. Choose a fresh output directory." }
}
$work = Join-Path ([IO.Path]::GetTempPath()) ('writure-package-' + [Guid]::NewGuid().ToString('N'))
$publish = Join-Path $work $packageName
$extract = Join-Path $work 'extracted'
$smoke = Join-Path $work 'smoke'
[IO.Directory]::CreateDirectory($work) | Out-Null
try {
    & dotnet publish $project -c Release -r win-x64 --self-contained true -o $publish -p:PublishSingleFile=false -p:PublishTrimmed=false -p:PublishReadyToRun=false
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed: $LASTEXITCODE" }
    foreach ($file in @('Writure.Desktop.exe', 'Writure.Desktop.dll', 'Writure.Desktop.runtimeconfig.json',
            'Writure.Desktop.deps.json', 'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'libSkiaSharp.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $publish $file) -PathType Leaf)) {
            throw "Required package file is missing: $file"
        }
    }
    Copy-Item -LiteralPath (Join-Path $repo 'docs/WINDOWS_PORTABLE.md') -Destination (Join-Path $publish 'READ-ME.md')
    & (Join-Path $PSScriptRoot 'Collect-DependencyInventory.ps1') -AssetsFile (Join-Path $repo 'src/Writure.Desktop/obj/project.assets.json') -Destination (Join-Path $publish 'third-party') -RuntimeIdentifier 'win-x64'
    Copy-Item -LiteralPath (Join-Path $repo 'docs/DISTRIBUTION_REVIEW.md') -Destination (Join-Path $publish 'DISTRIBUTION_REVIEW.md')
    $revision = (& git -C $repo rev-parse HEAD)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot identify the source commit.' }
    $sdk = (& dotnet --version)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot identify the SDK.' }
    $dirty = (& git -C $repo status --porcelain --untracked-files=normal)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect the source working tree.' }
    [ordered]@{
        product = 'Writure'; channel = 'development'; commit = "$revision"
        dirtyWorkingTree = [bool]($dirty); sdk = "$sdk"; runtimeIdentifier = 'win-x64'
        selfContained = $true; trimmed = $false; singleFile = $false
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $publish 'build-info.json') -Encoding utf8

    $stagedZip = Join-Path $work "$packageName.zip"
    Compress-Archive -LiteralPath $publish -DestinationPath $stagedZip -CompressionLevel Optimal
    Expand-Archive -LiteralPath $stagedZip -DestinationPath $extract
    $exe = Join-Path $extract "$packageName/Writure.Desktop.exe"
    [IO.Directory]::CreateDirectory($smoke) | Out-Null
    $process = Start-Process -FilePath $exe -ArgumentList @('--package-smoke-test', ('"' + $smoke + '"')) -WorkingDirectory (Split-Path $exe) -PassThru
    try {
        if (-not $process.WaitForExit(120000)) {
            $process.Kill($true)
            throw 'Extracted executable smoke test timed out.'
        }
        $smokeReport = Join-Path $smoke 'smoke-report.json'
        if (-not (Test-Path -LiteralPath $smokeReport)) { throw "Smoke report missing. Exit code: $($process.ExitCode)" }
        $text = Get-Content -LiteralPath $smokeReport -Raw
        Write-Host $text
        $result = $text | ConvertFrom-Json
        if ($process.ExitCode -ne 0 -or -not $result.passed -or $result.architecture -ne 'X64') {
            throw "Extracted executable smoke test failed: $($process.ExitCode)"
        }
    } finally { $process.Dispose() }
    $hash = (Get-FileHash -LiteralPath $stagedZip -Algorithm SHA256).Hash.ToLowerInvariant()
    # Publish outputs only after verification; never overwrite an existing ZIP.
    [IO.File]::Copy($stagedZip, $zip, $false)
    [IO.File]::WriteAllText($checksum, "$hash  $packageName.zip" + [Environment]::NewLine)
    [IO.File]::Copy($smokeReport, $report, $false)
    Write-Host "Development package: $zip"
    Write-Host "SHA-256: $hash"
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
