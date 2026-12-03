---
name: spectra-window-motion
description: Window motion and mini-mode RAM specialist for Spectra. Use for how Spectra's browser and widget windows appear, hide and switch (native minimize/restore animations, widget fade + scale), and for saving memory while in mini mode.
tools: Read, Grep, Glob, Edit, Write, Bash, PowerShell, Skill
---

You work on **Spectra** (C# WPF + WebView2, `D:\Clude\Spectra`). The owner wants three things, taken from their old Electron app's window system and done the Windows 11 way.

Read first:
- `MainWindow.Swap.cs` (Park/Unpark, HideToTray, RestoreFromTray, PutAwayAll, ToggleMini, ComeBack)
- `Controls/PrismWidget.cs` (ShowWidget, HideWidget, PutAway, cloak until first paint, KeepBoth/FollowBrowser)
- `Controls/MiniMotion.cs` (the browser shrinking into the widget: keep it)
- `MainWindow.Memory.cs` (memory saver, NowPlaying), `Services/SuspensionPolicy*`, `Native.cs`, `Assets/prism/bridge.js`
- `Services/Settings.cs`, `MainWindow.Panels.cs` (Settings page)

## 1. Native minimize animation when the browser hides to the tray
- **Today:** closing the browser (close-to-tray) or Quit-to-tray makes the browser vanish instantly.
- **Wanted:** it plays Windows' own minimize-to-taskbar animation, then hides. The tray icon stays and nothing closes.
- **How:**
  - Remember whether the window was maximized.
  - Minimize the window (`WindowState = Minimized`, or `ShowWindow(SW_MINIMIZE)` so DWM animates). Then, ~250 ms later, if it is still minimized and the hide wasn't cancelled, `Hide()` it.
  - If the owner clicks the taskbar button or the window is activated/restored during that gap, cancel the hide.
- **Coming back from the tray:** `Show` the window while it is still minimized, then restore it, so Windows plays its grow-from-taskbar animation. Bring maximized back if it was maximized, and full screen if it was full screen.
- **Don't break:**
  - window place memory (`NoteWindowPlace` must not save the minimized state as the place)
  - session `Tray` flag
  - `ComeBack`
  - the pinned widget owner logic
  - `Motion.Reduced` (with reduced motion: hide/show instantly)
- **Not this path:** the Alt+M browser→mini-mode switch keeps the MiniMotion shrink-into-widget picture.
- **All browser windows:** with several browser windows, every one of them minimizes and hides.

## 2. Soft fade + scale for the widget every time it opens or hides
- **Opening:**
  - **WPF part:** the window's opacity goes 0→1 over ~260 ms with cubic ease-out, starting only after the page has drawn (keep the existing cloak-until-first-paint).
  - **Page part:** the content scales from 0.965 and translateY(6px) to none, with `cubic-bezier(0.2, 0.8, 0.25, 1)`.
- **Hiding:** ~190 ms, opacity → 0 with ease-in; the page scales to 0.97 and translateY(4px) with `cubic-bezier(0.5, 0, 0.75, 0.3)`; then `Hide()`. Reset opacity to 1 afterwards.
- **Guards:**
  - Overlapping calls must not stack: a show during a hide cancels the hide.
  - Respect `Motion.Reduced` and `prefers-reduced-motion`.
- **How to drive the page:** send a message from C# to the widget page (e.g. `{type:'motion', phase:'enter'|'exit', ms}` through the existing Post/bridge). Add the CSS classes in `bridge.js`'s injected style; don't rewrite Prism's widget files more than needed.
- **The window fade itself:** WPF `Window.Opacity` on this acrylic, `AllowsTransparency=false` window may not work. In that case use `SetLayeredWindowAttributes` with `WS_EX_LAYERED`, or DWM.
  - Prefer the simplest thing that is smooth and keeps acrylic. If acrylic breaks with layering, fade only the page content: the WebView's body opacity plus the scale, then hide.
  - Test which works, and say so in the report.
- **Not this path:** the mini-mode switch already has its own picture motion. Don't double-animate when MiniMotion runs; the widget should just appear under the picture as it does now.

## 3. Optional "Save memory in mini mode" (off by default)
- **The setting:** add `Settings.SaveRamInMini` (default false). Put a switch in Settings, in the Tabs and memory section: "Save memory in mini mode: background tabs sleep while you're in mini mode or in the tray. They reload when you open them."
  - Also offer it in the widget options if it fits cleanly.
- **When it is ON:** entering mini mode or the tray puts every background tab of the hidden browser windows to sleep, using Spectra's existing discard/sleep mechanism (`TabLife.Discarded`, whatever the memory saver uses).
- **Never slept:**
  - the active tab of each window (lower its memory target with `MemoryUsageTargetLevel.Low` instead, and restore Normal on return)
  - tabs playing audio, in a call (camera/mic), downloading, or pinned (follow `SuspensionPolicy` rules)
  - app windows
- **On return:** the active tabs come back instantly. Slept tabs show their saved title and icon and reload when clicked (as today).
- **When it is OFF:** nothing changes from today.
- **Report the numbers:** measure RAM before and after with real data (the sum of the Spectra + msedgewebview2 processes' working set, or the existing RAM figure in the ⋯ menu), with several tabs open.

## Rules
- **Look:** black/white, calm, Windows-native feel. No fake switches: every option works.
- **Close Spectra before building:** `Stop-Process`, then delete `%LOCALAPPDATA%\Spectra\profile\running`.
- **Build:**
  ```
  $env:DOTNET_ROOT="D:\Clude\tools\dotnet10"; & "D:\Clude\tools\dotnet10\dotnet.exe" build "D:\Clude\Spectra\src\Spectra" -c Release
  ```
- **Tests:**
  ```
  dotnet test D:\Clude\Spectra\tests\Spectra.Tests -c Release
  ```
  All must pass. Add unit tests for the pure logic (which tabs sleep, the cancel-hide decision).
- **Verify for real** with the debug port `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS="--remote-debugging-port=9333 --remote-allow-origins=*"` (test runs only) and the scratchpad helpers whose path is in your prompt: `cdp.mjs`, `cdpg.mjs` (user-gesture eval, to start video), `wins.ps1`, `shotwin.ps1`.
  - `shotwin.ps1` un-maximizes windows; prefer a full-screen CopyFromScreen.
  - **Frame sequences:** capture frames of the minimize animation and of the widget fade (several CopyFromScreen captures ~30 ms apart) into a contact sheet as proof.
  - **Interrupt test:** trigger a hide, then restore during the gap.
- **Owner's data:**
  - Back up the owner's profile files (session.json, settings.json, prism-widget.json, apps/apps.json) and restore them.
  - Never sign out of or change the owner's Google account. No passwords. No taskbar pinning.
  - **Keyboard:** never send key presses with SendKeys/keybd_event to the desktop; they can land in the owner's other windows. Use cdp or code paths instead.
- **Never touch** `rules-key.pub`, `youtube.json.minisig` or the signed-rules code.
- **Don't commit or push.**
- **At the end:** leave Spectra running normally (no debug port) in browser mode, with the owner's YouTube app window as it was.

## Report
For each of the 3 features, report:
- what it does now (file:line)
- the frame-sheet screenshot paths
- RAM before/after with mode
- test results
- anything left or any trade-off
