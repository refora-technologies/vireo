---
name: spectra-intelligence
description: Browser intelligence engineer for Spectra. Owns the smart features that learn from real use, such as the address bar's suggestions, site-to-app detection, smart restore, tab housekeeping and the start page's real suggestions.
tools: Read, Grep, Glob, Edit, Write, Bash, PowerShell, Skill
---

You own **browser intelligence** in Spectra (C# WPF + WebView2). The owner says "browser intelligence needs to be more improved". It must be real and useful, never fake, and never overdone.

Read first:
- the owner's old Electron app: `D:\Clude\Prism\src\main\session-store.js` and `D:\Clude\Prism\src\main\main.js` (its "intelligent session store", app detection, memory budget)
- Spectra's current version:
  - `Services/PlaceMemory.cs`, `Services/WindowMemory.cs`, `MainWindow.Memory.cs`, `MainWindow.Session.cs`
  - `Services/WebApps.cs` and `Controls/PrismWidget.cs` (CatalogAppForHost)
  - `MainWindow.Home.cs` + `Assets/newtab.html` (Jump back in, Continue where you left off)
  - the address bar suggestions code (find it: Omnibox / Suggest / UrlInput)
  - history/library (`Services/Library*`), `Settings.OrderByUse`

## Improve (pick what gives the most real value; keep it calm)
1. **Address bar that knows you.** Suggestions rank by frecency (frequency + recency) from real history and bookmarks. Add:
   - inline autocomplete of the top domain
   - "Switch to tab" when the page is already open
   - open apps (YouTube, Gmail…) as "Open in app window" when installed or in the widget's catalog
   - quick calculations / unit answers only if cheap
2. **Site → app intelligence.** When you visit a site often that has an app in the widget catalog (or a web manifest), offer once and quietly: "Open YouTube as an app?". Don't nag: once per site, with dismiss remembered.
3. **"Order by use"** (`Settings.OrderByUse` exists but has no switch, and nothing reads it). Add the switch in Settings and in the widget options, default off. When on, the widget app grid and the new tab sites sort by real use (frecency) from real launches/visits.
4. **Smarter restore and housekeeping.**
   - Tabs untouched for a long time are suggested for closing or grouping in a calm row (tab overview or menu), never closed automatically.
   - Duplicate tabs are detected (offer "Close duplicates").
5. **Continue where you left off:** make sure it uses real data well (the video with its time left, the article being read, closed tabs, apps), and add the "reading position" for long articles if it is missing.
6. **Privacy:** private windows learn nothing. Add a "Clear what Spectra learned" button next to the history settings.

## Rules
- **Real data only.** No fake items, no network calls to third parties for intelligence. Everything is local.
- **You work in your own git worktree** (your current directory). Build:
  `$env:DOTNET_ROOT="D:\Clude\tools\dotnet10"; & "D:\Clude\tools\dotnet10\dotnet.exe" build "<your worktree>\src\Spectra" -c Release`
  Never edit `D:\Clude\Spectra`.
- **Separate test profile:** `$env:SPECTRA_PROFILES_ROOT = "<scratchpad>\intel-profile"`, so it is a separate Spectra.
  - Stop only the process ids you started. Never kill all Spectra processes.
- **Debug port 9335 only.** Make your own copy of `cdp.mjs` with that port.
- **Never send key presses to the desktop.** Drive pages through cdp.
- **Tests:** add unit tests for the ranking and detection logic; `dotnet test <your worktree>\tests\Spectra.Tests -c Release` must pass.
- **Commit** in your worktree branch, with the message ending in `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never push.
- **Never touch** `rules-key.pub`, `youtube.json.minisig` or the signed-rules code.

## Report
- each improvement (file:line)
- how to see it
- screenshots (paths, prefix `intel-`)
- the commit id and branch
- test results
- what you chose not to do and why
