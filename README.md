<div align="center">
  <img src="src/Vireo/Assets/vireo-256.png" alt="Vireo" width="112" height="112" />
  <h1>Vireo</h1>
  <p><b>The quiet browser for Windows and Android: no ads, no trackers, one-click saving of the videos you watch, and a real download manager inside.</b></p>
  <p>
    <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-2CC7A6?style=flat-square" alt="Windows 10 and 11" />
    <img src="https://img.shields.io/badge/Android-8%2B-2CC7A6?style=flat-square" alt="Android 8 and later" />
    <img src="https://img.shields.io/github/license/refora-technologies/vireo?style=flat-square&color=2CC7A6" alt="License" />
    <img src="https://img.shields.io/github/v/release/refora-technologies/vireo?style=flat-square&color=2CC7A6" alt="Release" />
  </p>
  <p>
    <a href="https://vireo.reforatech.com/">Website</a> &nbsp;·&nbsp;
    <a href="https://github.com/refora-technologies/vireo/releases/latest">Download</a> &nbsp;·&nbsp;
    <a href="docs/FEATURES.md">Features in detail</a> &nbsp;·&nbsp;
    <a href="PRIVACY.md">Privacy</a> &nbsp;·&nbsp;
    <a href="https://github.com/refora-technologies/vireo/issues">Report a problem</a>
  </p>
</div>

<p align="center">
  <img src="docs/screenshots/hero.png" alt="Vireo on Windows, the start page with the Downloads panel, and on an Android phone" width="900" />
</p>

## Overview

**Vireo** by Refora Technologies is a browser for people who want the web clean, quick and private, on the computer and
the phone. Ads, trackers and pop-ups are stopped before they load. The video or song a page is playing gets a **Download**
button with every quality the site offers. Big downloads carry on after a break or a restart. Hidden tabs fall asleep so
even a laptop with 4 GB of memory stays responsive. There is nothing to add: the things other browsers leave to
extensions are built in.

On Windows, pages are shown by Microsoft's WebView2 engine (the Chromium engine that is part of Windows); on Android, by
Android System WebView. Sites work as they do in other modern browsers. Everything around the page, from the tabs to the
download manager, is Vireo's own.

## Screenshots

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/welcome-dark.png" alt="The welcome tour on the first start: a line becomes Vireo's bird" /></td>
    <td width="50%"><img src="docs/screenshots/downloads-dark.png" alt="The Downloads panel beside the start page, two big files coming down" /></td>
  </tr>
  <tr>
    <td><sub><b>Welcome</b>: a short tour of what Vireo does that other browsers don't, then one choice: light, dark or automatic.</sub></td>
    <td><sub><b>Downloads</b>: the speed right now, pause and resume, scheduling, and downloads that carry on after a break.</sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/start-page-dark.png" alt="The start page in the dark look" /></td>
    <td><img src="docs/screenshots/start-page-light.png" alt="The same start page in the light look" /></td>
  </tr>
  <tr>
    <td colspan="2"><sub><b>Your look</b>: light, dark, or following Windows. The same calm look as the phone app.</sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/settings-dark.png" alt="Settings as a page of its own, with sections down the side and a search field" /></td>
    <td align="center"><img src="docs/screenshots/downloader.png" alt="The downloader's own small window by the clock" width="280" /></td>
  </tr>
  <tr>
    <td><sub><b>Settings</b>: a page of their own, with a search field.</sub></td>
    <td><sub><b>The downloader alone</b>: keeps going by the clock when the browser is closed, using very little memory.</sub></td>
  </tr>
</table>

<p align="center">
  <img src="docs/screenshots/android.png" alt="Vireo on Android: the welcome tour, the start page, Downloads and Settings" width="900" />
  <br><sub><b>On Android</b>: the welcome tour, the start page, Downloads with its own notification, and Settings.</sub>
</p>

## Key features

- **Clean pages:** ads and trackers are blocked before they load, with EasyList, EasyPrivacy, Peter Lowe's and AdGuard's
  lists, video ads included. Pop-up windows and surprise new tabs are stopped. Turn blocking off for one site in two
  clicks if it misbehaves.
- **Save what you watch:** a Download button sits on every video and audio player, listing its qualities. Vireo
  understands plain files, HLS and DASH streams, live streams (recorded until you stop) and videos whose picture and
  sound come separately, which it joins into one MP4 itself, with no outside tools. Protected (DRM) content is recognised
  and never downloaded.
- **A real download manager:** big files come down over several connections at once, survive a dropped connection or a
  restart, and can be queued and speed-limited. It can also live by the clock on its own (about 10 MB), start with
  Windows, offer links you copy, sort files into folders, check checksums, and sleep or shut down the computer when done.
- **Private by default:** clean links (tracking tags removed), secure connections preferred, your network address hidden
  from video-call scripts, and private windows that leave nothing behind but the files you choose to keep.
- **Light on memory:** hidden tabs are frozen, then freed, and wake with their page when you return. Made for low-end
  laptops as much as for fast desktops.
- **Find anything:** Ctrl+K opens one box for your open tabs, bookmarks, history and Vireo's commands; All tabs shows
  every tab as a picture; Reader view shows just the text.
- **Shred:** close every tab and delete every site's cookies and data at once, or only this site's, with an animation
  of your choice. History, bookmarks and downloads stay.
- **Your way:** tabs on any side, pinned sites on the start page, bookmarks in folders, search keywords, and separate
  profiles for work and home that stay on your computer.
- **Keeps itself current:** updates download in the background, are checked against a published checksum, and install
  when you close Vireo. No administrator prompts.

Everything, in detail: [docs/FEATURES.md](docs/FEATURES.md).

## Installation

### Windows

**Requirements:** 64-bit Windows 10 (version 1809 or later) or Windows 11.

1. Download `VireoSetup.exe` from the [latest release](https://github.com/refora-technologies/vireo/releases/latest).
2. Run it. Vireo installs for your account only and needs no administrator rights. If your computer does not have
   Microsoft's WebView2 engine yet, setup fetches it for you.
3. Vireo opens when setup finishes and shows a short welcome. To make it your default browser, open Windows Settings →
   Apps → Default apps.

### Android

**Requirements:** Android 8 or later.

1. On the phone, download `Vireo-Android.apk` from the [latest release](https://github.com/refora-technologies/vireo/releases/latest)
   (`Vireo-Android-32bit.apk` for older 32-bit phones).
2. Open it. Android asks once to allow installing apps from your browser or file manager; allow it, then install.
3. Vireo checks for its own updates, shows a dot when one is ready, and downloads it only when you press Download.

Every file in a release has its SHA-256 beside it (`VireoSetup.exe.sha256`, `Vireo-Android.apk.sha256`). To check the
Windows installer yourself: `Get-FileHash .\VireoSetup.exe -Algorithm SHA256`.

> **About antivirus warnings.** Vireo is not code-signed yet, and a new unsigned program that downloads files can be
> flagged by some antivirus products' behaviour monitors. Vireo only downloads what you ask it to, reads no other program's
> data, and its full source is here to inspect. If your antivirus flags it, please tell us in an issue.

## Using Vireo responsibly

Vireo saves what your browser is already playing, for offline viewing. Only download what you have the right to: your
own content, content under a licence that allows it, or what the site's terms permit. Vireo never breaks copy protection.
See [TERMS.md](TERMS.md).

## Technical stack

- **Framework:** .NET 10: WPF on Windows, .NET for Android on the phone, sharing the same core (blocking, downloads, media)
- **Web engine:** Microsoft Edge WebView2 (Chromium) on Windows, Android System WebView on Android
- **Media:** Vireo's own HLS and DASH readers, MP4 joiner and MPEG-TS converter (no ffmpeg needed)
- **Blocking:** Vireo's own filter engine for the Adblock Plus list format
- **Installer:** Inno Setup 6

## Building from source

```
dotnet build src/Vireo -c Release
dotnet test tests/Vireo.Tests
powershell -ExecutionPolicy Bypass -File build.ps1    # the installer, in out\installer
powershell -File scripts/build-android.ps1             # a test build of the Android app, in out\android
```

You need the .NET 10 SDK, Inno Setup 6 for the installer, and the .NET Android workload for the phone app
([docs/ANDROID.md](docs/ANDROID.md)). [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) has the rest:
the browser self-test, the local test server and how releases are made.

## Contributing

Bug reports, testing and pull requests are welcome; see [CONTRIBUTING.md](CONTRIBUTING.md). To report a security problem,
please follow [SECURITY.md](SECURITY.md) instead of opening an issue.

## License

Vireo is free software, released under the [GNU General Public License v3.0](LICENSE).
Copyright © 2026 Refora Technologies. Third-party components and their licences are listed in
[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
