<#
.SYNOPSIS
  Builds the Uix release artifacts into artifacts/release (SPEC §2.1) and smoke-tests them.

.DESCRIPTION
  Artifacts (<v> = SemVer from Directory.Build.props, <pep> = its PEP 440 form):
    uix-<v>-win-x64.zip            one folder: uix.exe, Uix.Inspector.exe (+ wwwroot), Uix.NativeHost.exe, extension/ (production
                                   bundle), LICENSE, THIRD-PARTY-NOTICES.md, README.md
    uix-extension-<v>.zip          the production bundle of the browser extension (manifest at the root)
    uix_client-<pep>-py3-none-any.whl, uix_client-<pep>.tar.gz   Python client
    SHA256SUMS.txt                 sha256sum format over all of the above
  Never touches artifacts/mcp (Release configuration, -p:SkipMcpMirror=true) and never the registry; the smoke tests
  (tools/smoke-release.ps1) work in a temp folder and use a private registry hive.

.PARAMETER Version
  Expected version. Must equal <Version> in Directory.Build.props (change it with tools/version.ps1 -Set).

.PARAMETER OutDir
  Output folder (default: artifacts/release). Its previous content is removed; it must be artifacts/release (or a folder below it) or
  a folder in the temp directory.

.PARAMETER SelfContained
  Bundle the .NET runtime (win-x64) instead of requiring the .NET 10 Desktop Runtime.

.PARAMETER SkipSmoke
  Do not run tools/smoke-release.ps1 afterwards.

.EXAMPLE
  pwsh tools/package.ps1
  pwsh tools/package.ps1 -Version 1.0.0-rc.1 -SelfContained
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string]$OutDir,
    [switch]$SelfContained,
    [switch]$SkipSmoke
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path -Parent $PSScriptRoot
$utf8 = [System.Text.UTF8Encoding]::new($false)
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Step([string]$text) { Write-Host "==> $text" -ForegroundColor Cyan }

# ---------------------------------------------------------------- version
# Sources only: the extension build is refreshed by the publish below and checked again afterwards.
& pwsh -NoProfile -File (Join-Path $PSScriptRoot 'version.ps1') -Check -Quiet -SkipBuildOutputs
$propsVersion = [regex]::Match([System.IO.File]::ReadAllText((Join-Path $root 'Directory.Build.props'), $utf8), '<Version>([^<]+)</Version>').Groups[1].Value
if (-not $Version) { $Version = $propsVersion }
if ($Version -ne $propsVersion) {
    throw "-Version $Version differs from Directory.Build.props ($propsVersion). Run: pwsh tools/version.ps1 -Set $Version"
}
$pep = [regex]::Match([System.IO.File]::ReadAllText((Join-Path $root 'python/pyproject.toml'), $utf8), '(?m)^version = "([^"]+)"').Groups[1].Value

# ---------------------------------------------------------------- output folder
$artifacts = [System.IO.Path]::GetFullPath((Join-Path $root 'artifacts'))
if (-not $OutDir) { $OutDir = Join-Path $artifacts 'release' }
$OutDir = [System.IO.Path]::GetFullPath($OutDir)
# The folder is wiped below: only artifacts/release (or below) or a folder inside the temp directory, never build outputs or artifacts/mcp.
$releaseRoot = Join-Path $artifacts 'release'
$tempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath()).TrimEnd([System.IO.Path]::DirectorySeparatorChar)
function Test-Under([string]$path, [string]$parent, [switch]$Strict) {
    $sep = [System.IO.Path]::DirectorySeparatorChar
    ($path.StartsWith($parent + $sep, [StringComparison]::OrdinalIgnoreCase)) -or (-not $Strict -and $path -ieq $parent)
}
if (-not ((Test-Under $OutDir $releaseRoot) -or (Test-Under $OutDir $tempRoot -Strict))) {
    throw "-OutDir must be $releaseRoot (or a folder below it) or a folder inside $tempRoot`: $OutDir"
}
if (Test-Path $OutDir) { Remove-Item -Recurse -Force $OutDir }
$null = New-Item -ItemType Directory -Force $OutDir
$work = Join-Path $OutDir '.work'
$appName = "uix-$Version-win-x64"
$stage = Join-Path $work $appName
$null = New-Item -ItemType Directory -Force $stage

# ---------------------------------------------------------------- .NET apps (one shared folder)
$runtimeArgs = if ($SelfContained) { @('--self-contained', 'true') } else { @('--self-contained', 'false') }
foreach ($project in 'src/Uix.Cli/Uix.Cli.csproj', 'src/Uix.Inspector/Uix.Inspector.csproj', 'src/Uix.NativeHost/Uix.NativeHost.csproj') {
    Step "dotnet publish $project"
    & dotnet publish (Join-Path $root $project) -c Release -r win-x64 @runtimeArgs -o $stage --nologo `
        -p:SkipMcpMirror=true -p:DebugType=none
}
# Debug symbols, XML docs and the Inspector's source maps (vite builds them for development) are not part of the package.
Get-ChildItem $stage -Recurse -File -Include *.pdb, *.xml, *.map | Remove-Item -Force

Step 'extension (production bundle)'
& pwsh -NoProfile -File (Join-Path $PSScriptRoot 'version.ps1') -Check -Quiet   # the manifest of the fresh build matches
$extensionSource = Join-Path $artifacts 'browser-extension/prod'
if (-not (Test-Path (Join-Path $extensionSource 'manifest.json'))) { throw "Missing $extensionSource (the extension is built by the Uix.NativeHost project)." }
Copy-Item -Recurse $extensionSource (Join-Path $stage 'extension')

foreach ($doc in 'LICENSE', 'THIRD-PARTY-NOTICES.md', 'README.md') {
    Copy-Item (Join-Path $root $doc) (Join-Path $stage $doc)
}

# ---------------------------------------------------------------- guards
Step 'guards'
$forbidden = Get-ChildItem $stage -Recurse -File | Where-Object {
    $_.Name -match '(?i)(\.Tests?\.|^xunit|^Uix\.TestApp|testhost|Microsoft\.TestPlatform|Microsoft\.Testing\.)'
}
if ($forbidden) { throw "Test files in the package: $($forbidden.FullName -join ', ')" }
foreach ($required in 'uix.exe', 'uix.dll', 'Uix.Inspector.exe', 'Uix.NativeHost.exe', 'Uix.NativeHost.deps.json', 'wwwroot/index.html', 'extension/manifest.json') {
    if (-not (Test-Path (Join-Path $stage $required))) { throw "Missing in the package: $required" }
}
& pwsh -NoProfile -File (Join-Path $PSScriptRoot 'smoke-release.ps1') -CheckExtensionFolder (Join-Path $stage 'extension') -Version $Version

# ---------------------------------------------------------------- zips
Step 'zip archives'
$appZip = Join-Path $OutDir "$appName.zip"
[System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $appZip, [System.IO.Compression.CompressionLevel]::Optimal, $true)
$extZip = Join-Path $OutDir "uix-extension-$Version.zip"
[System.IO.Compression.ZipFile]::CreateFromDirectory((Join-Path $stage 'extension'), $extZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

# ---------------------------------------------------------------- Python
Step 'python wheel + sdist'
# Built from a copy: setuptools writes *.egg-info/build next to the sources.
$pyCopy = Join-Path $work 'python'
$null = New-Item -ItemType Directory -Force $pyCopy
Get-ChildItem (Join-Path $root 'python') -Force | Where-Object { $_.Name -notin 'build', 'dist', '.venv', '.ruff_cache', '.pytest_cache' -and $_.Name -notlike '*.egg-info' } |
    Copy-Item -Destination $pyCopy -Recurse -Force
Get-ChildItem $pyCopy -Recurse -Directory -Filter __pycache__ | Remove-Item -Recurse -Force
& python -m build --sdist --wheel --outdir $OutDir $pyCopy | Out-Null
foreach ($expected in "uix_client-$pep-py3-none-any.whl", "uix_client-$pep.tar.gz") {
    if (-not (Test-Path (Join-Path $OutDir $expected))) { throw "python -m build did not produce $expected" }
}

Remove-Item -Recurse -Force $work

# ---------------------------------------------------------------- checksums
Step 'SHA256SUMS.txt'
$lines = Get-ChildItem $OutDir -File | Where-Object Name -ne 'SHA256SUMS.txt' | Sort-Object Name | ForEach-Object {
    "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)"
}
[System.IO.File]::WriteAllText((Join-Path $OutDir 'SHA256SUMS.txt'), ($lines -join "`n") + "`n", $utf8)

Get-ChildItem $OutDir | Format-Table Name, Length -AutoSize | Out-String | Write-Host

if (-not $SkipSmoke) {
    Step 'smoke tests'
    & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'smoke-release.ps1') -ReleaseDir $OutDir -Version $Version
}
Write-Host "Release $Version ready in $OutDir"
