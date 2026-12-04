# Spectra for Android

The Android app is `src/Spectra.Android`. It is not a second copy of Spectra: it compiles the desktop's own core files
(`src/Spectra/Media`, `Blocking`, `Downloads`, part of `Services`, `Models/GrabbedItem.cs`) and uses the desktop's own page
scripts and start page (`src/Spectra/Assets`). A fix to a site, a stream or the blocker is made once and reaches both.

## What is the same, what is different

| | Windows | Android |
|---|---|---|
| Page engine | WebView2 (Chromium) | Android System WebView (Chromium) |
| Blocking | engine request event | `ShouldInterceptRequest`; a refused request gets an answer with no body (fails like a dead connection) |
| Page scripts | `AddScriptToExecuteOnDocumentCreated` | androidx.webkit document-start scripts (every frame) |
| Page messages | `chrome.webview` | `spectraHost` (WebMessageListener); `bridge.js` gives pages the same `chrome.webview`, so the same scripts run |
| Answers' types (finding streams) | seen by the app | not shown to apps: `netwatch.js` looks at the page's own fetch/XHR answers |
| Blocker start-up | built from the lists | read from a ready-built file (`filters.bin`), built once a day in a separate process (`:filters`) |
| Downloads after closing | tray downloader | an Android foreground service (`BackgroundDownloads`, type dataSync) with a progress notification |
| Private windows | separate environment | a WebView profile (`spectra-private`), deleted when the last private tab closes |
| Copied links | clipboard watch | "Share to Spectra" from any app |
| Extensions, sleep/shut down when done, import from other browsers' files | yes | not possible on Android (bookmarks.html import instead) |

## Build

Tools (Android SDK, JDK, the .NET android workload) are installed with `dotnet workload install android` and
`dotnet build src/Spectra.Android -t:InstallAndroidDependencies -f net10.0-android -p:AndroidSdkDirectory=<dir> -p:JavaSdkDirectory=<dir> -p:AcceptAndroidSDKLicenses=True`.

- Preview (id `com.reforatech.spectra.preview`, "Spectra Preview", test-signed, 64-bit phones):
  `powershell -File scripts/build-android.ps1` -> `out/android/Spectra-Preview.apk`. Add `-Emulator` for x86_64 too.
- Release (id `com.reforatech.spectra`, signed with Refora's Android key, one APK per processor kind):
  `powershell -File scripts/build-android.ps1 -Release -KeyStore <path> -KeyAlias spectra` (asks for the key's password)
  -> `out/android/Spectra-Android.apk` (64-bit ARM) and `Spectra-Android-32bit.apk` (32-bit ARM), each with a `.sha256`.

Release builds are compiled ahead of time in full (`RunAOTCompilation`): measured on a cheap phone, the blocker's first
checks are 3-4 times faster that way and start-up is unchanged.

## Updates

`Updater.cs` checks GitHub's latest release once a day. Attach both APKs and their `.sha256` files to the release; the app
downloads the right one for its processor, checks the SHA-256 and hands it to Android, which asks the person to confirm and
refuses any package not signed with the same key. Previews never update themselves.

**The signing key cannot change.** A release signed with another key cannot update an installed Spectra: people would have to
uninstall (and lose their data). Keep the key store backed up in two places.

## Test on a phone

USB debugging on, `adb devices` shows the phone. Install with `adb install -r out/android/Spectra-Preview.apk`.
Desktop's test pages work from the phone through `adb reverse tcp:4173 tcp:4173` while `node tests/server/server.mjs` runs:
open `http://127.0.0.1:4173/pages/hls.html` in Spectra, then the menu's Videos.

Checked on a budget Android 13 phone: start 1.2 s, blocker ready in 0.5 s with 19 MB, CNN blocked, HLS and
YouTube saved as MP4 (picture and sound joined), Page Grabber, downloads in the background, background play.

## Not done yet

Profiles, sync with desktop Spectra, the self-test on Android (the desktop's runs on Windows only), a release workflow on
GitHub.
