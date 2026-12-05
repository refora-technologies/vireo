# Gets the page engine Vireo ships (engine\engine.json) and unpacks it to out\engine, ready for builds and the installer.
#
#   powershell -ExecutionPolicy Bypass -File scripts\get-engine.ps1 [-Cache <folder>]
#
# The package is Microsoft's own WebView2 Fixed Version runtime. It is used only when its SHA-256 matches engine.json and
# its signature (and that of the engine's main files) is Microsoft's. Downloads are kept in the cache folder
# (VIREO_ENGINE_CACHE, or out\engine-cache), because Microsoft keeps only the two newest major versions online.
param([string]$Cache)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$spec = Get-Content (Join-Path $root 'engine\engine.json') -Raw | ConvertFrom-Json
if (-not $Cache) { $Cache = if ($env:VIREO_ENGINE_CACHE) { $env:VIREO_ENGINE_CACHE } else { Join-Path $root 'out\engine-cache' } }
New-Item -ItemType Directory -Force $Cache | Out-Null
$target = Join-Path $root 'out\engine'
$stamp = Join-Path $target '.version'

if ((Test-Path $stamp) -and ((Get-Content $stamp -Raw).Trim() -eq $spec.version) -and (Test-Path (Join-Path $target 'msedgewebview2.exe'))) {
    Write-Output "Engine $($spec.version) is ready in out\engine"
    return
}

function Test-Microsoft([string]$path) {
    $sig = Get-AuthenticodeSignature $path
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
        throw "$path is not signed by Microsoft ($($sig.Status), $($sig.SignerCertificate.Subject))."
    }
}

$cab = Join-Path $Cache $spec.file
$ok = (Test-Path $cab) -and ((Get-FileHash $cab -Algorithm SHA256).Hash.ToLower() -eq $spec.sha256)
if (-not $ok) {
    foreach ($url in $spec.sources) {
        Write-Output "Downloading $($spec.file)..."
        try {
            $ProgressPreference = 'SilentlyContinue'
            Invoke-WebRequest $url -OutFile "$cab.part" -UseBasicParsing
            Move-Item -Force "$cab.part" $cab
            if ((Get-FileHash $cab -Algorithm SHA256).Hash.ToLower() -eq $spec.sha256) { $ok = $true; break }
            Write-Warning "$url gave a file with the wrong SHA-256."
            Remove-Item $cab -ErrorAction SilentlyContinue
        }
        catch { Write-Warning "$url : $($_.Exception.Message)" }
    }
}
if (-not $ok) { throw "Could not get $($spec.file) with SHA-256 $($spec.sha256)." }
Test-Microsoft $cab

Write-Output "Unpacking engine $($spec.version)..."
$work = Join-Path $root 'out\engine-unpack'
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $work | Out-Null
& expand.exe $cab -F:* $work | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'expand failed.' }
$inner = Get-ChildItem $work -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'msedgewebview2.exe') } | Select-Object -First 1
if (-not $inner) { throw 'The package has no msedgewebview2.exe.' }
foreach ($f in 'msedgewebview2.exe', 'msedge.dll', 'msedge_renderer.dll', 'EmbeddedBrowserWebView.dll') {
    $p = Get-ChildItem $inner.FullName -Recurse -Filter $f | Select-Object -First 1
    if (-not $p) { throw "The package has no $f." }
    Test-Microsoft $p.FullName
}
$version = (Get-Item (Join-Path $inner.FullName 'msedgewebview2.exe')).VersionInfo.FileVersion
if ($version -ne $spec.version) { throw "The package holds engine $version, not $($spec.version)." }

Remove-Item -Recurse -Force $target -ErrorAction SilentlyContinue
Move-Item $inner.FullName $target
Remove-Item -Recurse -Force $work
# The engine's page processes run in an app container: on Windows 10 they need these to read the engine's files
# (Microsoft's instructions for the Fixed Version; harmless on Windows 11).
& icacls $target /grant '*S-1-15-2-2:(OI)(CI)(RX)' /T /Q | Out-Null
& icacls $target /grant '*S-1-15-2-1:(OI)(CI)(RX)' /T /Q | Out-Null
Set-Content -Path $stamp -Value $spec.version -NoNewline -Encoding ascii
Write-Output "Engine $($spec.version) is ready in out\engine"
