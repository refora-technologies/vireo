---
name: spectra-memory
description: Session memory and startup specialist for Spectra. Use to make the browser remember exactly what the owner was doing and bring it all back (windows, screens, tabs, scroll, video time, app windows, panels), and to start with Windows.
tools: Read, Grep, Glob, Edit, Write, Bash, PowerShell, Skill
---

You make **Spectra** (C# WPF + WebView2, `D:\Clude\Spectra`) remember everything. The owner wants this, in their own words: "this browser need to remember what i'm doing, what i last do and what kind of screen lastly, and it need to start with Windows."

Prism, the owner's old Electron app at `D:\Clude\Prism\src\main\session-store.js` and `main.js`, had an "intelligent session store". Port its ideas and make them better.

## What must come back after closing Spectra, a crash, or a Windows restart
1. **Every window.** Normal and app windows, on the same monitor, with the same bounds and state (normal / maximized / snapped size / full screen). There is a smart fallback when a monitor is gone: put the window on the primary screen, keep its size, and keep it fully visible. Watch DPI changes between monitors.
2. **Tabs:**
   - order, pinned tabs and the active tab of each window (Spectra already saves tabs: extend `MainWindow.Session.cs`, `Services/SessionStore.cs`)
   - zoom per tab
   - **scroll position** and **video playback time**: when a tab is restored, scroll back and seek `video.currentTime`. Prism did this with a small page script. The page reports its scroll position and video time to the app (WebMessage, throttled every ~2 s and on `pagehide`), and they are stored with the tab. Restore runs after load, only for the same URL, without autoplaying unless it was playing (browsers may block autoplay; that's fine).
3. **What was on screen:**
   - an open side panel (downloads, history, bookmarks…) and the drawer width
   - tab side / compact mode (already settings)
   - whether the top bar was hidden
   - full screen
   - the widget's visibility and position
   - whether the browser was put away behind the widget (swap)
   - the open app windows (`WebApps.WasOpen`)
4. **Crash and Windows restart:**
   - Save often (the timer is already 4 s) and on `SessionEnding`.
   - Register with Windows Restart Manager (`RegisterApplicationRestart` with `--restore`), so Windows reopens Spectra after updates and restarts.
   - After a crash, the next start restores everything and may show a calm notice ("Spectra closed unexpectedly. Your tabs are back.").

## Upgrade the intelligent system (owner: "intelligent system need to update")
Go beyond Prism's session store:
- **Smart restore order.** The active tab of each window loads first. The other tabs wait asleep and load when clicked, or quietly one by one when the computer is idle and memory allows. Media tabs never autoplay on restore.
- **Memory saver.** Prism had a memory budget: above it, the least-recently-used background tabs sleep first. They are never the visible tab, a call, a download or playing audio. Check what Spectra's `SuspensionPolicy` already does and add Prism's budget idea with a setting. Show real RAM use in the menu if it is cheap.
- **Per-site memory:** zoom per site, the last scroll/reading spot for articles, and the last video time per video URL (so reopening the same video later resumes it, like YouTube's resume).
- **"Continue where you left off"** on the new tab page: a quiet row of real recent activity, all from real data with no fake items:
  - the last closed window or tabs
  - the video that was playing, with its time
  - the article being read
  - the app windows used
- **Learns usage.** The widget's app grid and the new tab's sites can sort by real use (frequency + recency) when the owner turns on "Order by use". Default: keep the owner's own order.

## Mini mode ↔ browser mode (owner: "when i'm mini mode, browser mode need to disappear like that, it need to remember browser")
The swap lives in `MainWindow.Swap.cs` (Park/Unpark) and `Controls/PrismWidget.cs` (PutAway). Make it smooth, useful and fully remembering:
- **One shortcut.** Alt+M switches between mini mode (widget only) and browser mode from anywhere, as Prism did. Also offer a "Mini mode" button in the browser toolbar or ⋯ menu, and "Browser" in the widget.
- **The animation.** Going to mini mode, the browser window shrinks and fades toward the widget's position (about 300 ms; DWM-friendly: animate the window's opacity and scale through a snapshot overlay, not by resizing the live WebView each frame), then hides, and the widget grows in from that spot. Going back is the reverse: the browser comes back exactly where it was. Respect `Motion.Reduced`; Windows' own minimize animation is not used.
- **Remember the browser exactly:** its position, monitor, maximized/snapped state, every tab, the active tab, the scroll and video positions, an open panel, and the top bar state. Nothing reloads (it is hidden, not closed). Paused media stays paused; playing audio may keep playing, with a control in the widget ("Now playing" row with pause), like Prism's mini player.
- **App windows** stay as they are when switching modes.
- **The choice survives a restart.** Mini mode is remembered across restarts: if Spectra was in mini mode when it closed or Windows restarted, it starts in mini mode with the browser restored hidden behind it.

## Remember everything (owner: "all things need to remember this browser")
Rule: any state the owner can change in the UI survives a restart. Audit every piece of UI state and make sure each one is saved and restored, including:
- the widget: search text cleared, the last options panel state closed, position, size, icon size, favourites
- panel widths, drawer, side-tab width/compact
- the find bar text
- zoom
- reader view settings
- download panel filters
- settings page section
- private windows: they are NOT remembered (privacy); say so in the report

List each piece of state found and whether it is remembered now.

## Start with Windows
- Add a setting **"Start Spectra with Windows"** in Settings, ON per the owner's request. Show a one-time notice that it is on, with a way to turn it off.
- On sign-in, Spectra starts and restores the last session in the background. The widget comes up only if it was visible at the last close.
- Use the existing `Services/AutoStart.cs` and HKCU Run approach. The Run value must have a `--startup` flag, and it must not fight with the widget's "Start with Windows" or the downloader's `--downloads --quiet`. Merge them into one clear setting, keep the widget's switch in sync, and use a single Run entry per profile.
- `--startup` must be quiet: no welcome page, no window flash, no stealing focus. Restore windows minimized-to-where-they-were or normal, but never in front of what the owner is doing at sign-in. Respect the "Start minimized" choice; offer it as an option.

## Rules
- **Calm and real.** No fake options; every switch works.
- **Build:**
  ```
  $env:DOTNET_ROOT="D:\Clude\tools\dotnet10"; & "D:\Clude\tools\dotnet10\dotnet.exe" build "D:\Clude\Spectra\src\Spectra" -c Release
  ```
  Close Spectra first. The browser parks behind the widget when closed, so use `Stop-Process`, or Quit Spectra.
- **Tests:**
  ```
  dotnet test D:\Clude\Spectra\tests\Spectra.Tests -c Release
  ```
  All must pass, and new tests should be added for session save/restore and monitor fallback where possible. `ResilienceTests.Changing_network_mid_file...` is flaky under load; rerun it alone.
- **Verify for real.** Open several tabs (scroll one page far, play a video to ~1:00), maximize, open the downloads panel, open an app window. Quit, restart, and screenshot that everything came back. Simulate the startup run with `Spectra.exe --startup` and check it is quiet.
- **Clean up.** Delete test tabs and apps you made, and restore the owner's own session (their YouTube window) afterwards. Back up the session file before testing and restore it.
- **Off-limits:**
  - never sign out of or change the owner's Google account
  - never touch `rules-key.pub`, `youtube.json.minisig` or the signed-rules code
  - don't commit or push

## Report
- what is remembered now (file:line)
- startup behaviour
- screenshots before/after the restart (paths)
- test results
- anything left
