<#
.SYNOPSIS
  Smoke tests against the packed release artifacts (called by tools/package.ps1; also usable on its own).

.DESCRIPTION
  -ReleaseDir: verifies SHA256SUMS.txt, unpacks uix-<v>-win-x64.zip into a temp folder and runs uix.exe --version/--help/status
  (private pipe, never starts a daemon), Uix.NativeHost.exe (refuses a missing caller origin, log in the temp folder),
  `uix ext install/status/uninstall` against a private registry hive (never HKCU) and checks the Inspector assets; checks the
  extension zip; installs the wheel into a fresh temp venv and imports it; lists the sdist.
  -CheckExtensionFolder: only the checks of an unpacked extension (production bundle).
  Everything runs in a temp folder that is removed at the end. No UI is started, no input is sent, no browser is touched.
#>
[CmdletBinding(DefaultParameterSetName = 'Release')]
param(
    [Parameter(ParameterSetName = 'Release', Mandatory)][string]$ReleaseDir,
    [Parameter(ParameterSetName = 'Extension', Mandatory)][string]$CheckExtensionFolder,
    [Parameter(Mandatory)][string]$Version
)

$ErrorActionPreference = 'Stop'
$utf8 = [System.Text.UTF8Encoding]::new($false)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$ProdExtensionId = 'ojlnpanoofjepfhkkehjgkmfeggbnkbn'
$failures = [System.Collections.Generic.List[string]]::new()

function Check([bool]$condition, [string]$what) {
    if ($condition) { Write-Host "  ok    $what" } else { Write-Host "  FAIL  $what" -ForegroundColor Red; $failures.Add($what) }
}

function Get-ExtensionId([string]$publicKeyBase64) {
    $hash = [System.Security.Cryptography.SHA256]::HashData([Convert]::FromBase64String($publicKeyBase64))
    $hex = [Convert]::ToHexString($hash).ToLowerInvariant().Substring(0, 32)
    -join ($hex.ToCharArray() | ForEach-Object { [char](97 + [Convert]::ToInt32([string]$_, 16)) })
}

function Test-ExtensionFolder([string]$folder, [string]$label) {
    Write-Host "extension: $label"
    $manifestPath = Join-Path $folder 'manifest.json'
    Check (Test-Path $manifestPath) "$label has manifest.json at its root"
    if (-not (Test-Path $manifestPath)) { return }
    $m = [System.IO.File]::ReadAllText($manifestPath, $utf8) | ConvertFrom-Json -AsHashtable
    $numeric = ($Version -split '[-+]')[0]
    Check ($m['manifest_version'] -eq 3) "$label manifest_version 3"
    Check ($m['version'] -eq $numeric) "$label version $numeric (numeric)"
    Check ($m['version_name'] -eq $(if ($numeric -ne $Version) { $Version } else { $null })) "$label version_name $Version"
    Check (($m['optional_host_permissions'] -join ',') -eq '<all_urls>') "$label optional_host_permissions ['<all_urls>']"
    Check (-not $m.ContainsKey('host_permissions')) "$label has no fixed host_permissions (production build)"
    Check (-not $m.ContainsKey('externally_connectable')) "$label has no externally_connectable"
    Check (($m['permissions'] -join ',') -eq 'nativeMessaging,scripting,tabs,webNavigation,storage,alarms') "$label permissions unchanged"
    Check ((Get-ExtensionId $m['key']) -eq $ProdExtensionId) "$label key gives the production id $ProdExtensionId"
    Check ($m['name'] -eq 'Uix Bridge') "$label is the production build (name)"
    $files = Get-ChildItem $folder -Recurse -File
    Check (($files | Where-Object Extension -eq '.map').Count -eq 0) "$label has no source maps"
    $offending = $files | Where-Object { [System.IO.File]::ReadAllText($_.FullName, $utf8) -match 'WebSocket|testTransport|__UIX_TEST__|ws://' }
    Check ($null -eq $offending) "$label contains no WebSocket/test transport code$(if ($offending) { ': ' + ($offending.Name -join ', ') })"
}

function Invoke-Exe([string]$exe, [string[]]$arguments, [hashtable]$environment = @{}) {
    $psi = [System.Diagnostics.ProcessStartInfo]::new($exe)
    foreach ($a in $arguments) { $psi.ArgumentList.Add($a) }
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.RedirectStandardInput = $true
    $psi.UseShellExecute = $false
    foreach ($name in 'UIX_PIPE', 'UIX_EXE', 'UIX_CDP_ENDPOINTS', 'UIX_SAP_TEST_ROT', 'UIX_NATIVE_HOST_TRUSTED_SERVER') { $null = $psi.Environment.Remove($name) }
    foreach ($k in $environment.Keys) { $psi.Environment[$k] = $environment[$k] }
    $p = [System.Diagnostics.Process]::Start($psi)
    $p.StandardInput.Close()
    $stdout = $p.StandardOutput.ReadToEndAsync()
    $stderr = $p.StandardError.ReadToEndAsync()
    if (-not $p.WaitForExit(60000)) { $p.Kill($true); throw "$exe $arguments did not exit within 60 s" }
    [pscustomobject]@{ Exit = $p.ExitCode; Out = $stdout.Result; Err = $stderr.Result }
}

if ($PSCmdlet.ParameterSetName -eq 'Extension') {
    Test-ExtensionFolder $CheckExtensionFolder 'extension folder'
    if ($failures.Count -gt 0) { throw "Extension check failed: $($failures -join '; ')" }
    exit 0
}

$ReleaseDir = [System.IO.Path]::GetFullPath($ReleaseDir)
$temp = Join-Path ([System.IO.Path]::GetTempPath()) "uix-smoke-$([guid]::NewGuid().ToString('N').Substring(0, 12))"
$null = New-Item -ItemType Directory $temp
try {
    $pep = [regex]::Match((Get-ChildItem $ReleaseDir -Filter 'uix_client-*.tar.gz' | Select-Object -First 1).Name, '^uix_client-(.+)\.tar\.gz$').Groups[1].Value

    Write-Host 'checksums'
    $sums = Get-Content (Join-Path $ReleaseDir 'SHA256SUMS.txt')
    $expected = @("uix-$Version-win-x64.zip", "uix-extension-$Version.zip", "uix_client-$pep-py3-none-any.whl", "uix_client-$pep.tar.gz")
    foreach ($name in $expected) {
        $line = $sums | Where-Object { $_ -match "  $([regex]::Escape($name))$" }
        $ok = $line -and (Test-Path (Join-Path $ReleaseDir $name)) -and
            ($line.Split(' ')[0] -eq (Get-FileHash (Join-Path $ReleaseDir $name) -Algorithm SHA256).Hash.ToLowerInvariant())
        Check $ok "SHA256SUMS.txt matches $name"
    }
    Check ($sums.Count -eq $expected.Count) 'SHA256SUMS.txt lists exactly the four artifacts'

    # ------------------------------------------------------------ app zip
    Write-Host 'app zip'
    $appDir = Join-Path $temp 'app'
    [System.IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $ReleaseDir "uix-$Version-win-x64.zip"), $appDir)
    $app = Join-Path $appDir "uix-$Version-win-x64"
    Check (Test-Path $app) "zip contains the folder uix-$Version-win-x64"
    foreach ($f in 'uix.exe', 'Uix.Inspector.exe', 'Uix.NativeHost.exe', 'Uix.NativeHost.deps.json', 'wwwroot/index.html', 'extension/manifest.json', 'LICENSE', 'THIRD-PARTY-NOTICES.md', 'README.md') {
        Check (Test-Path (Join-Path $app $f)) "package contains $f"
    }
    Check ((Get-ChildItem $app -Recurse -File -Include *.pdb, *.map).Count -eq 0) 'package contains no .pdb and no source maps'
    $uix = Join-Path $app 'uix.exe'

    $r = Invoke-Exe $uix @('--version')
    Check ($r.Exit -eq 0 -and $r.Out.Trim().StartsWith($Version)) "uix --version prints $Version (got '$($r.Out.Trim())')"
    $r = Invoke-Exe $uix @('--help')
    Check ($r.Exit -eq 0 -and $r.Out -match 'daemon' -and $r.Out -match 'ext') 'uix --help lists the commands'
    $pipe = "uix.smoke.$([guid]::NewGuid().ToString('N'))"
    $r = Invoke-Exe $uix @('status', '--pipe', $pipe)
    Check ($r.Exit -ne 0 -and ($r.Out + $r.Err) -match '(?i)not running|no daemon') "uix status on a private pipe reports no daemon (exit $($r.Exit), never starts one)"

    $hostLog = Join-Path $temp 'native-host.log'
    $r = Invoke-Exe (Join-Path $app 'Uix.NativeHost.exe') @() @{ UIX_NATIVE_HOST_LOG = $hostLog }
    Check ($r.Exit -eq 2 -and (Test-Path $hostLog) -and ((Get-Content $hostLog -Raw) -match 'refused caller')) 'Uix.NativeHost.exe starts and refuses a missing caller origin (exit 2)'

    $hive = Join-Path $temp 'hive.dat'
    $extRoot = Join-Path $temp 'uix-root'
    $r = Invoke-Exe $uix @('ext', 'install', '--browser', 'all', '--registry-hive', $hive, '--root', $extRoot)
    Check ($r.Exit -eq 0) "uix ext install into a private hive (exit $($r.Exit)) $($r.Err.Trim())"
    Check ($r.Out -match [regex]::Escape((Join-Path $app 'extension'))) 'uix ext install points to the bundled extension folder'
    $r = Invoke-Exe $uix @('ext', 'status', '--json', '--pipe', $pipe, '--registry-hive', $hive, '--root', $extRoot)
    $status = if ($r.Exit -eq 0) { $r.Out | ConvertFrom-Json } else { $null }
    $registrations = @($status.browsers)
    Check ($registrations.Count -ge 3 -and -not ($registrations | Where-Object { $_.problem })) "uix ext status: every browser registered ($($registrations.browser -join ', '))"
    $hostPaths = $registrations.hostPath | Select-Object -Unique
    Check (@($hostPaths).Count -eq 1 -and $hostPaths.StartsWith($extRoot) -and (Test-Path $hostPaths) -and $hostPaths.EndsWith('Uix.NativeHost.exe')) "native host copied from the release folder to $hostPaths"
    Check ((@($status.hostCopies) -match [regex]::Escape($Version)).Count -gt 0) "host copy named after version $Version ($($status.hostCopies -join ', '))"
    Check ([bool](@($registrations.origins) -contains "chrome-extension://$ProdExtensionId/")) 'registration allows the production extension origin'
    if ($hostPaths -and (Test-Path $hostPaths)) {
        $copyLog = Join-Path $temp 'native-host-copy.log'
        $r = Invoke-Exe $hostPaths @('chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/') @{ UIX_NATIVE_HOST_LOG = $copyLog }
        Check ($r.Exit -eq 2) 'installed host copy runs and refuses a foreign extension origin (exit 2)'
    }
    $r = Invoke-Exe $uix @('ext', 'uninstall', '--registry-hive', $hive, '--root', $extRoot)
    Check ($r.Exit -eq 0) 'uix ext uninstall from the private hive'
    $r = Invoke-Exe $uix @('ext', 'status', '--json', '--pipe', $pipe, '--registry-hive', $hive, '--root', $extRoot)
    Check ($r.Exit -eq 0 -and -not (($r.Out | ConvertFrom-Json).browsers | Where-Object { -not $_.problem })) 'after uninstall no browser is registered'

    Write-Host 'inspector assets'
    $index = [System.IO.File]::ReadAllText((Join-Path $app 'wwwroot/index.html'), $utf8)
    $assets = [regex]::Matches($index, '(?:src|href)="([^"#?]+)"') | ForEach-Object { $_.Groups[1].Value } | Where-Object { $_ -notmatch '^(https?:|data:)' }
    Check (@($assets).Count -ge 2) "index.html references its assets ($(@($assets).Count))"
    foreach ($a in $assets) { Check (Test-Path (Join-Path $app "wwwroot/$($a.TrimStart('/').TrimStart('.').TrimStart('/'))")) "inspector asset $a exists" }
    Check (Test-Path (Join-Path $app 'Uix.Inspector.dll')) 'Uix.Inspector.dll next to the exe'
    Check ((Get-ChildItem $app -Recurse -Filter 'WebView2Loader.dll').Count -ge 1 -or (Get-ChildItem $app -Filter 'Microsoft.Web.WebView2.Core.dll').Count -eq 1) 'WebView2 assemblies present'

    Test-ExtensionFolder (Join-Path $app 'extension') 'app zip extension/'

    # ------------------------------------------------------------ extension zip
    $extDir = Join-Path $temp 'extension'
    [System.IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $ReleaseDir "uix-extension-$Version.zip"), $extDir)
    Test-ExtensionFolder $extDir 'extension zip'

    # ------------------------------------------------------------ Python
    Write-Host 'python'
    $venv = Join-Path $temp 'venv'
    & python -m venv $venv
    $py = Join-Path $venv 'Scripts/python.exe'
    $r = Invoke-Exe $py @('-m', 'pip', 'install', '--no-index', '--no-deps', '--disable-pip-version-check', '-q', (Join-Path $ReleaseDir "uix_client-$pep-py3-none-any.whl"))
    Check ($r.Exit -eq 0) "wheel installs into a fresh venv $($r.Err.Trim())"
    $script = @"
import importlib.metadata as md
import uix
from uix import Client, UixClient, connect, UixError, ActionDeniedError, PROTOCOL_VERSION, METHODS
assert uix.__version__ == '$pep', uix.__version__
assert md.version('uix-client') == '$pep', md.version('uix-client')
assert PROTOCOL_VERSION == 1
assert 'action.click' in METHODS and 'page.snapshot' in METHODS
assert any(str(f).endswith('LICENSE') for f in md.files('uix-client')), 'LICENSE missing in dist-info'
print('ok', uix.__version__)
"@
    $r = Invoke-Exe $py @('-I', '-c', $script)
    Check ($r.Exit -eq 0 -and $r.Out -match "ok $([regex]::Escape($pep))") "import uix in the venv (version $pep, basic imports) $($r.Err.Trim())"
    $sdist = Join-Path $ReleaseDir "uix_client-$pep.tar.gz"
    # Python's tarfile, not tar.exe: Git's tar on PATH misreads drive letters.
    $listing = & python -c "import sys, tarfile; print('\n'.join(tarfile.open(sys.argv[1]).getnames()))" $sdist
    foreach ($f in 'pyproject.toml', 'src/uix/__init__.py', 'src/uix/_generated/protocol.py', 'LICENSE', 'README.md') {
        Check ($listing -contains "uix_client-$pep/$f") "sdist contains $f"
    }
}
finally {
    Remove-Item -Recurse -Force $temp -ErrorAction SilentlyContinue
}

if ($failures.Count -gt 0) {
    Write-Host "$($failures.Count) smoke check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'All smoke checks passed.' -ForegroundColor Green
exit 0
