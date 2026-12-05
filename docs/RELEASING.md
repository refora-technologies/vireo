# Releasing Vireo

Only maintainers release. A release is a version tag, built by GitHub Actions into a draft, tried on real machines, then
published by hand. Installed copies of Vireo only ever see published releases.

## 1. Prepare

1. Merge everything that goes into the release into `main`.
2. Set the version in `src/Vireo/Vireo.csproj` (`<Version>1.2.0</Version>`). Versions are `major.minor.patch`:
   patch for fixes, minor for new features, major for changes that break something people rely on. The Android app takes
   the same version from there (and its build number, 1.2.0 = 10200): every release carries both apps.
3. Write `release-notes/1.2.0.md`: what changed, in plain words, for the people using Vireo. One file covers both
   apps (GitHub's release page shows it all), but each app shows only its own part: a line `<!-- for: desktop -->`,
   `<!-- for: phone -->` or `<!-- for: both -->` (hidden on GitHub) says whose the text after it is, until the next
   such line; with none, text is for both. A section headed `### On the phone` is always the phone's alone. Give
   each app an opening paragraph of its own, as `release-notes/1.3.0.md` does.
4. Check the page engine. Vireo ships its own engine (Microsoft's WebView2 Fixed Version runtime, Chromium) in its
   `Engine` folder, named in `engine/engine.json`; it never updates by itself. A release must carry the newest stable
   engine Microsoft has published (the release workflow refuses an older one). The **Engine watch** workflow opens a
   pull request (`engine: <version>`) the day Microsoft publishes a new one: test and merge it before releasing. A new
   engine alone is reason enough for a patch release (it carries Chromium's security fixes).

   `scripts/get-engine.ps1` fetches the engine named in `engine.json` into `out\engine` (checked against its SHA-256 and
   Microsoft's signature); builds link it in beside `Vireo.exe`. Microsoft keeps only the two newest major versions online,
   so the maintainer keeps every package that was shipped.
5. Run everything on a Windows machine:

   ```
   powershell -ExecutionPolicy Bypass -File scripts\get-engine.ps1
   dotnet test tests/Vireo.Tests
   node tests/server/server.mjs                     # in a second window
   set VIREO_DATA=.data\selftest
   src\Vireo\bin\Release\net10.0-windows10.0.19041.0\Vireo.exe --selftest out\shots http://127.0.0.1:4173
   ```

   The self-test must end with exit code 0. Look through `out\shots` for anything that looks wrong.
6. Commit the version and the notes ("Vireo 1.2.0") and merge to `main`.

## 2. Tag

```
git tag v1.2.0
git push origin v1.2.0
```

The **Release build** workflow checks that the tag, the version and the notes agree, runs the tests, builds
`VireoSetup.exe` and its `.sha256`, attests the build, and creates a **draft** release with both files.

## 2b. Add the Android app to the draft

The workflow builds only the Windows installer: the Android key never leaves the maintainer's computer. Build the signed
packages there (it asks for the key's password), then add the four files to the draft release, names unchanged:

```
powershell -File scripts/build-android.ps1 -Release -KeyStore <path to vireo-release.keystore> -KeyAlias vireo
gh release upload v1.2.0 out/android/Vireo-Android.apk out/android/Vireo-Android.apk.sha256 out/android/Vireo-Android-32bit.apk out/android/Vireo-Android-32bit.apk.sha256
```

Phones find the release the same way as Windows does, show a dot and "Vireo 1.2.0 is out", and download only when the
person presses Download (Android then asks to install, and checks the signature).

## 3. Try the draft

Download `VireoSetup.exe` from the draft and check, on at least one machine that had the previous version:

- it installs over the previous version and keeps the tabs, history and settings;
- Vireo starts, and Settings → About shows the new version;
- a fresh install on a machine without Vireo works, and so does uninstalling;
- on a phone with the previous version: the release APK installs over it and keeps the tabs; What's new shows once.

## 4. Publish

Publish the draft on GitHub. From then on, every installed Vireo finds it within a day (or at its next start), downloads
it, checks it against `VireoSetup.exe.sha256`, and installs it when it closes.

Then check it from the outside, as an installed Vireo sees it (no sign-in): the release is found, its installer and checksum
are found by name, and the installer matches the checksum.

```
VIREO_LIVE=1 dotnet test tests/Vireo.Tests --filter Published_release_is_one_the_updater_can_install
```

The names are what keep updates working: the tag is `vX.Y.Z`, and the files are always `VireoSetup.exe` and
`VireoSetup.exe.sha256` (the release workflow names them so; never rename them by hand).

## If something is wrong after publishing

Publish a fixed version (1.2.1) as soon as possible. Do not delete a published release that people may already have
downloaded; mark it in its notes instead. The updater never moves anyone to an older version.

## Signing (later)

When Refora Technologies has a code-signing certificate, `Vireo.exe` and `VireoSetup.exe` are signed in the release
workflow, at the place marked there. Signed builds stop SmartScreen's "unknown publisher" warning and most antivirus false
alarms.
