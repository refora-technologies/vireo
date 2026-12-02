# Builds Spectra for Android.
#   Preview (test-signed, id com.reforatech.spectra.preview, both phone and emulator processors):
#     powershell -File scripts/build-android.ps1
#   Release (id com.reforatech.spectra, one APK per processor kind, signed with Refora's Android key):
#     powershell -File scripts/build-android.ps1 -Release -KeyStore <path to the .keystore> -KeyAlias spectra
#   The key's password is typed by the person releasing (it is read here, never stored or shown).
# Output: out/android/ (Spectra-Android.apk = 64-bit ARM, Spectra-Android-32bit.apk = 32-bit ARM, each with a .sha256 beside it).
param([switch]$Release, [switch]$Emulator, [string]$KeyStore = '', [string]$KeyAlias = 'spectra')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$out = Join-Path $repo 'out/android'
New-Item -ItemType Directory -Force $out | Out-Null
$project = Join-Path $repo 'src/Spectra.Android'
Remove-Item (Join-Path $project 'bin'), (Join-Path $project 'obj') -Recurse -Force -ErrorAction SilentlyContinue

if (-not $Release) {
  # Phones only (64-bit ARM): add -Emulator for a build that also runs on the x86_64 emulator.
  $rids = if ($Emulator) { 'android-arm64%3Bandroid-x64' } else { 'android-arm64' }
  if ($Emulator) { dotnet build $project -c Release } else { dotnet build $project -c Release "-p:RuntimeIdentifiers=$rids" }
  if ($LASTEXITCODE -ne 0) { exit 1 }
  $apk = Get-ChildItem (Join-Path $project 'bin/Release') -Recurse -Filter '*-Signed.apk' | Select-Object -First 1
  Copy-Item $apk.FullName (Join-Path $out 'Spectra-Preview.apk') -Force
  "Preview: $(Join-Path $out 'Spectra-Preview.apk')"
  exit 0
}

if (-not (Test-Path $KeyStore)) { throw "The key store was not found: $KeyStore" }
$secure = Read-Host -AsSecureString "Password for the Android signing key"
$env:SPECTRA_ANDROID_KEY_PASS = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))
try {
  # One build per kind of processor (a combined package would be twice the download).
  foreach ($pair in @(@('android-arm64', 'Spectra-Android.apk'), @('android-arm', 'Spectra-Android-32bit.apk'))) {
    $rid, $name = $pair
    Remove-Item (Join-Path $project 'bin'), (Join-Path $project 'obj') -Recurse -Force -ErrorAction SilentlyContinue
    dotnet build $project -c Release -p:SpectraRelease=true "-p:RuntimeIdentifiers=$rid" `
      -p:AndroidKeyStore=true "-p:AndroidSigningKeyStore=$KeyStore" "-p:AndroidSigningKeyAlias=$KeyAlias" `
      -p:AndroidSigningStorePass=env:SPECTRA_ANDROID_KEY_PASS -p:AndroidSigningKeyPass=env:SPECTRA_ANDROID_KEY_PASS
    if ($LASTEXITCODE -ne 0) { exit 1 }
    $apk = Get-ChildItem (Join-Path $project 'bin/Release') -Recurse -Filter '*-Signed.apk' | Select-Object -First 1
    $target = Join-Path $out $name
    Copy-Item $apk.FullName $target -Force
    $sum = (Get-FileHash $target -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -Path "$target.sha256" -Value "$sum  $name" -Encoding ascii
    "{0}  {1:N1} MB  sha256 {2}" -f $name, ((Get-Item $target).Length / 1MB), $sum
  }
}
finally { Remove-Item Env:SPECTRA_ANDROID_KEY_PASS -ErrorAction SilentlyContinue }

