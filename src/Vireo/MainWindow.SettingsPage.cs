using System.Text.Json;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// Settings as a page of its own in a tab (as other browsers have it): "Vireo / Settings" in the address, the sections down
/// the left, a search box over the rows, and the rows in one readable column. The page is Vireo's own document
/// (Assets/settings.html), drawn by the same kit as the side panels (kit.js); its rows come from here as parts (Ui.cs), and
/// what is used goes back as messages. Only Vireo's own settings document, in the tab's top frame, is heard or told
/// anything.
/// </summary>
public partial class MainWindow
{
    internal string SettingsUrl => $"https://{StartHost}/settings.html" + (_private ? "" : App.LightLook ? "#light" : App.BlackLook ? "#black" : "");

    internal static bool IsSettingsUrl(string url) => url.StartsWith($"https://{StartHost}/settings.html", StringComparison.Ordinal);

    /// <summary>The Settings tab is the one shown, and its page has drawn its rows.</summary>
    internal bool SettingsShowing => Active is { } tab && IsSettingsUrl(tab.Url) && _settingsDrawn && tab.View?.CoreWebView2 is { } core && core == _settingsCore;

    /// <summary>The Settings page's engine view (it is where the rows go), while there is one.</summary>
    private CoreWebView2? _settingsCore;
    private Ui? _settingsUi;
    private bool _settingsDrawn;
    /// <summary>How many times the Settings page's parts were used (for tests: a pick has arrived).</summary>
    private int _settingsUses;
    /// <summary>Words to put in the page's search box when it opens (Ctrl+Shift+Delete: "Clear browsing data").</summary>
    private string? _settingsAsk;

    /// <summary>Closes the Settings tab (for tests and the panels that replace it).</summary>
    internal async Task CloseSettingsAsync()
    {
        if (_tabs.FirstOrDefault(t => IsSettingsUrl(t.Url)) is { } tab) await CloseTabAsync(tab);
    }

    /// <summary>Opens Settings: the tab it is already in, or a new one.</summary>
    internal void ShowSettings() => _ = ShowSettingsAsync();

    internal async Task ShowSettingsAsync()
    {
        HideMenu();
        CloseDrawer();
        if (_tabs.FirstOrDefault(t => IsSettingsUrl(t.Url)) is { } open)
        {
            if (open != Active) await ActivateAsync(open);
            PostSettings(first: true); // drawn again, so it shows what is chosen now, from the section last looked at
            if (open.View is { } view) FocusPage(view);
            return;
        }
        _settingsDrawn = false;
        await OpenTabAsync(SettingsUrl, title: "Settings");
        // The page has the focus, not the address field (it is not a new tab to type in).
        await Dispatcher.InvokeAsync(() => { if (Active?.View is { } view) FocusPage(view); RefreshToolbar(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Ctrl+Shift+Delete: Settings, at "Clear browsing data".</summary>
    internal async Task ShowClearDataAsync()
    {
        _settingsAsk = "Clear browsing data";
        await ShowSettingsAsync();
    }

    // ---- The page's messages ----

    /// <summary>A message from Vireo's Settings page; true when it was one (heard only from that document's top frame).</summary>
    private bool OnSettingsMessage(BrowserTab tab, CoreWebView2 core, CoreWebView2Frame? frame, string source, JsonElement root, string type)
    {
        if (!type.StartsWith("settings-", StringComparison.Ordinal)) return false;
        if (frame is not null || !IsSettingsUrl(source)) return true;
        switch (type)
        {
            case "settings-hello":
                _settingsCore = core;
                _settingsDrawn = false;
                PostSettingsTheme();
                PostSettings(first: true);
                break;
            case "settings-drawn" when core == _settingsCore:
                _settingsDrawn = true;
                break;
            case "settings-use" when core == _settingsCore && _settingsUi is { } ui:
                _settingsUses++;
                if (root.TryGetProperty("n", out var n) && n.ValueKind == JsonValueKind.String && root.TryGetProperty("v", out var v))
                    ui.Answer(n.GetString()!, v);
                break;
            case "settings-section" when core == _settingsCore:
                // The section is remembered: Settings opens on it next time.
                var name = root.TryGetProperty("name", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "";
                if (!_private && name.Length is > 0 and < 60 && _settings.SettingsSection != name) { _settings.SettingsSection = name; _settings.Commit(); }
                break;
            case "settings-key" when core == _settingsCore && _capture is not null:
                static bool Flag(JsonElement r, string p) => r.TryGetProperty(p, out var x) && x.ValueKind == JsonValueKind.True;
                var vk = root.TryGetProperty("vk", out var k) && k.TryGetInt32(out var code) ? code : 0;
                var mods = (Flag(root, "ctrl") ? ModifierKeys.Control : 0) | (Flag(root, "alt") ? ModifierKeys.Alt : 0)
                    | (Flag(root, "shift") ? ModifierKeys.Shift : 0) | (Flag(root, "win") ? ModifierKeys.Windows : 0);
                if (vk is > 0 and < 256) CaptureKey(KeyInterop.KeyFromVirtualKey(vk), mods);
                break;
            case "settings-capture-end" when core == _settingsCore:
                if (_capture is not null) FinishCapture();
                break;
        }
        return true;
    }

    /// <summary>The look's colours to the Settings page (it follows the window's look, as the interface does).</summary>
    private void PostSettingsTheme()
    {
        if (_settingsCore is null) return;
        PostToSettings("settings-theme", new { vars = ThemeVars(), light = App.LightLook, black = App.BlackLook && !_private, reduced = Motion.Reduced });
    }

    /// <summary>
    /// The sections and their rows to the page. The first drawing opens on the section last looked at; later ones (a setting
    /// that changes what other rows say) keep the page where it is.
    /// </summary>
    private void PostSettings(bool first = false)
    {
        if (_settingsCore is null) return;
        var ui = new Ui();
        _settingsUi = ui;
        var list = SettingsSections(ui);
        var sections = list.Select(x => new { name = x.Name, glyph = x.Glyph, cards = x.Cards }).ToList();
        var ask = _settingsAsk;
        _settingsAsk = null;
        PostToSettings("settings", new { sections, overview = SettingsOverview(list), first, section = first && !_private ? _settings.SettingsSection : null, search = ask, icons = ui.AllIcons() });
    }

    /// <summary>
    /// The Overview at the top of Settings: one card per section, with how it is set now (a few short facts) and what is in
    /// it; a card opens its section. Above them, one line on what Vireo did this week. Nothing here is a setting itself.
    /// </summary>
    private object SettingsOverview(List<(string Name, string Glyph, UiNode[] Cards)> list)
    {
        var s = _settings;
        string On(bool on, string yes, string no) => on ? yes : no;
        var engine = SearchEngines.All.FirstOrDefault(e => e.Template == s.SearchTemplate)?.Name ?? "Your own search";
        var folder = string.IsNullOrEmpty(s.DownloadFolder) ? "Downloads" : System.IO.Path.GetFileName(s.DownloadFolder.TrimEnd('\\', '/')) is { Length: > 0 } f ? f : s.DownloadFolder;
        var profiles = Profiles.All().Count;
        var isDefault = !_private && DefaultBrowser.IsDefault();
        var facts = new Dictionary<string, (string?[] Chips, string Sub, string? Warn)>
        {
            ["Look"] = ([s.Look switch { "light" => "Light", "dark" => "Dark", "black" => "Black", _ => "Follows Windows" }, s.ColorTheme == "windows" ? "Grey" : "Teal",
                s.SmoothScroll switch { "zen" => "Soft scrolling", "quick" => "Quick scrolling", _ => null }], "Light or dark, colours, scrolling, the top bar", null),
            ["Privacy and blocking"] = ([On(s.BlockAds, "Ads and trackers blocked", "Blocking off"), $"Tracking prevention: {s.Tracking}", s.HttpsOnly ? "Secure connections first" : null],
                "Blocking, tracking, clearing data", s.BlockAds ? null : "Ads and trackers are not blocked"),
            ["History and suggestions"] = ([On(s.SuggestSites, "Suggestions on", "Suggestions off"), On(s.LearnHabits, "Learning", "Not learning"),
                (s.KeepVisitsDays is 30 or 365 ? s.KeepVisitsDays : 90) switch { 365 => "Visits kept a year", var d => $"Visits kept {d} days" }],
                "Suggestions, what Vireo learned, earlier sessions", null),
            ["Search"] = ([engine, On(s.SearchSuggestions, "Ideas as you type", "No ideas as you type")], "The search for what you type in the address bar", null),
            ["Downloads"] = ([folder, s.DownloadConnections == 0 ? "Connections: automatic" : $"{s.DownloadConnections} connections", s.Torrents ? "Torrents on" : "Torrents off"],
                "Where they go, speed, the Downloads window, torrents", null),
            ["Tabs and memory"] = ([s.TabSide switch { TabSide.Bottom => "Tabs at the bottom", TabSide.Left => "Tabs on the left", TabSide.Right => "Tabs on the right", _ => "Tabs on top" },
                !s.RestoreTabs ? "Starts fresh" : s.OpenWith == "new" ? "Opens on a new tab" : "Opens where you left off",
                TabSleepPolicy.ModeOf(s.TabSleep) switch { SleepMode.SaveMore => "Sleeping: save more", SleepMode.Off => "Sleeping off", _ => "Sleeping: automatic" }],
                "Tabs, starting and closing, sleeping", null),
            ["Browser"] = ([isDefault ? "Your default browser" : "Not the default browser"], "Default browser, bringing your data, extensions",
                isDefault || _private ? null : "Links from other programs open elsewhere"),
            ["Profiles"] = ([profiles == 1 ? "1 profile" : $"{profiles} profiles"], "Separate sign-ins, history and apps", null),
            ["Shortcuts"] = ([Shortcuts.Label("apps") is { Length: > 0 } apps ? $"Apps: {apps}" : null, Shortcuts.Label("newtab") is { Length: > 0 } nt ? $"New tab: {nt}" : null],
                "The keys for everything, yours to change", null),
            ["About"] = ([$"Vireo {Updater.Label(Updater.Current)}", On(s.AutoUpdate, "Updates by itself", "Updates by hand")], "Updates, release notes, your data", null),
        };
        var cards = list.Where(x => facts.ContainsKey(x.Name)).Select(x =>
        {
            var (chips, sub, warn) = facts[x.Name];
            return new { name = x.Name, glyph = x.Glyph, chips = chips.Where(c => !string.IsNullOrEmpty(c)).ToArray(), sub, warn };
        }).ToList();
        var (ads, trackers, _) = BlockDays.WeekKinds();
        var summary = !s.BlockAds ? "Blocking ads and trackers is off."
            : ads + trackers == 0 ? "Nothing blocked yet this week."
            : $"{Plural(trackers, "tracker")} and {Plural(ads, "ad")} blocked this week.";
        return new { summary, cards };

        static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n:N0} {word}s";
    }

    /// <summary>Draws the Settings page's rows again (something they show changed).</summary>
    internal void RefreshSettings()
    {
        if (_settingsCore is not null && _tabs.Any(t => t.View?.CoreWebView2 == _settingsCore)) PostSettings();
    }

    /// <summary>Tab sleeping (mockup 4): one choice, and under it what sleeping is doing now.</summary>
    private UiNode SleepRow(Ui ui)
    {
        var s = _settings;
        var (paused, freed, free) = SleepStatus();
        UiNode Tag(string text) => ui.Frame(ui.Text(text, 12, color: "Text2").Margin(8, 3, 8, 3), radius: 6, fill: "Surface3").Margin(0, 0, 6, 0);
        var sleepMode = TabSleepPolicy.ModeOf(s.TabSleep);
        string ModeName(SleepMode m) => m switch { SleepMode.SaveMore => "Save more memory", SleepMode.Off => "Off", _ => "Automatic" };
        return ui.Stack(
                ui.Row("Tab sleeping", "Tabs you have not used for a while pause, sooner the less you use them. They close to free memory only when Windows runs low, the least used first. Tabs playing sound, using the camera or holding unsent text are never touched.",
                    ui.MenuButton(ModeName(sleepMode), [
                        ("Automatic (recommended)", () => { s.TabSleep = "auto"; _settings.Commit(); RedrawSettings("sleep"); }),
                        ("Save more memory: pause after a minute, close sooner when memory is tight", () => { s.TabSleep = "more"; _settings.Commit(); RedrawSettings("sleep"); }),
                        ("Off: tabs only sleep when Windows is nearly out of memory", () => { s.TabSleep = "off"; _settings.Commit(); RedrawSettings("sleep"); }),
                    ], "ghost", hint: "Tab sleeping")),
                ui.Across(
                    Tag(paused == 1 ? "1 tab paused" : $"{paused} tabs paused"),
                    freed > 0 ? Tag($"{freed} closed to free memory") : null,
                    free > 0 ? Tag($"{Format.Bytes(free)} free") : null).Margin(16, 0, 14, 14));
    }

    /// <summary>One part of the Settings page drawn again (the Shortcuts, the update card): the rest stays as it is.</summary>
    private void RedrawSettings(string slot)
    {
        if (_settingsCore is null || _settingsUi?.Redraw(slot) is not { } part) return;
        PostToSettings("settings-slot", new { name = slot, node = part.Node, icons = part.Icons });
    }

    private void PostToSettings(string type, object data)
    {
        if (_settingsCore is not { } core) return;
        try
        {
            if (!IsSettingsUrl(core.Source)) { _settingsCore = null; return; }
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new { t = type, d = data }, Host.ShellView.Json));
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { _settingsCore = null; }
    }

    /// <summary>For tests: runs a script in the Settings page and gives back its answer (JSON).</summary>
    internal async Task<string> SettingsEvalAsync(string script)
    {
        if (_settingsCore is not { } core) return "null";
        try { return await core.ExecuteScriptAsync(script); } catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { return "null"; }
    }

    /// <summary>For tests: gives the Settings page the keyboard (as a click on it would), then runs a script there.</summary>
    internal async Task<string> SettingsClickAsync(string script)
    {
        if (Active is { } tab && IsSettingsUrl(tab.Url) && tab.View is { } view) FocusPage(view);
        await Task.Delay(60);
        return await SettingsEvalAsync(script);
    }

    // ---- The sections ----

    /// <summary>Settings, section by section: its name, its icon in the list on the left, and its cards of rows.</summary>
    private List<(string Name, string Glyph, UiNode[] Cards)> SettingsSections(Ui ui)
    {
        void Save() => _settings.Commit();
        var s = _settings;

        // The look and the colours: put on at once, everywhere, without starting again.
        var looks = ui.Card(
            ui.Row("Look", "Light or dark for Vireo itself. Black: pure black behind everything, for screens that turn black off",
                ui.Choice<string>([("Follow Windows", "system"), ("Light", "light"), ("Dark", "dark"), ("Black", "black")], s.Look is "light" or "dark" or "black" ? s.Look : "system", v =>
                {
                    if (s.Look == v) return;
                    s.Look = v; Save();
                    App.ChangeLook(v, s.ColorTheme);
                })),
            // The colour theme: Vireo's own teal, or Windows' accent colour with Mica and greys.
            ui.Row("Colour theme", Native.CanUseMica ? "Teal: Vireo's own colours. Grey: neutral greys with frosted glass, and the black-and-white bird" : "Teal: Vireo's own colours. Grey: neutral greys and the black-and-white bird",
                ui.Choice<string>([("Teal", "vireo"), ("Grey", "windows")], s.ColorTheme == "windows" ? "windows" : "vireo", v =>
                {
                    if (s.ColorTheme == v) return;
                    s.ColorTheme = v; Save();
                    App.ChangeLook(s.Look, v);
                })),
            ui.Row("Dark pages", "Sites that have a dark look show it", ui.Switch(s.DarkPages, on => { s.DarkPages = on; Save(); })),
            ui.Row("Hide the top bar", $"It slides away while you are in the page and comes back, moving the page down, when you rest the pointer near the top, or with Alt{(Shortcuts.Label("address") is { Length: > 0 } a ? " or " + a : "")}.", ui.Switch(s.HideTopBar, on => { s.HideTopBar = on; Save(); ApplyBarModeEverywhere(); })),
            ui.Row("Hide the top bar in app windows", "Installed sites and apps opened from Apps get the whole window.", ui.Switch(s.HideTopBarInApps, on => { s.HideTopBarInApps = on; Save(); ApplyBarModeEverywhere(); })),
            ui.Row("Smooth scrolling", "The mouse wheel glides and settles softly, in every tab and every box that scrolls (a touchpad keeps its own)",
                ui.Choice<string>([("Soft", "zen"), ("Quick", "quick"), ("Off", "off")], s.SmoothScroll is "zen" or "quick" ? s.SmoothScroll : "off",
                    v => { s.SmoothScroll = v; Save(); ApplySmoothScrollEverywhere(); })),
            ui.Row("Show scrollbars", "Off: pages and Vireo show none; the wheel, touchpad and touch still scroll.", ui.Switch(s.ShowScrollbars, on => { s.ShowScrollbars = on; Save(); ApplyScrollbarsEverywhere(); })),
            ui.Row("Bookmarks bar", "Under the toolbar, with your folders",
                ui.Choice<string>([("On the start page", "start"), ("Always", "always"), ("Off", "off")], s.BookmarksBar, v => { s.BookmarksBar = v; Save(); UpdateBookmarksBar(); })));

        var tabs = ui.Card(
            ui.Row("Where the tabs go", "Left and right make a list that can fold to icons",
                ui.Choice<TabSide>([("Top", TabSide.Top), ("Bottom", TabSide.Bottom), ("Left", TabSide.Left), ("Right", TabSide.Right)], s.TabSide, SetTabSide)),
            // The same three choices as the phone. Your other tabs wait, using no memory, until you click them.
            ui.Row("When Vireo opens", "Your other tabs wait, using no memory",
                ui.Choice<string>([("Where you left off", "last"), ("New tab", "new"), ("Start fresh", "fresh")],
                    !s.RestoreTabs ? "fresh" : s.OpenWith == "new" ? "new" : "last",
                    v => { s.RestoreTabs = v != "fresh"; s.OpenWith = v == "new" ? "new" : "last"; Save(); if (v == "fresh") SessionStore.DeleteCurrent(SessionPath); })),
            ui.Row("Fold the side list to icons", "Only when tabs are on the left or right.", ui.Switch(s.VerticalCollapsed, on =>
            {
                if (s.VerticalCollapsed != on) OnCollapseTabs(this, new System.Windows.RoutedEventArgs());
            })),
            ui.Row("Shred animation", "How your tabs go when you shred them in All tabs",
                ui.Choice<string>([("Splash", "splash"), ("Ribbons", "ribbons"), ("Into the button", "button"), ("Slash", "slash"), ("Cross-cut", "crosscut")],
                    Controls.ShredMotion.Kinds.Contains(s.ShredMotion) ? s.ShredMotion : "splash", v => { s.ShredMotion = v; Save(); })),
            ui.Row("Remember where you were in pages", "Tabs come back scrolled where you left them, and a video you reopen carries on from where you stopped. Kept on this computer only, never for private windows.",
                ui.Switch(s.RememberPlaces, on => { s.RememberPlaces = on; Save(); if (!on) Places?.Clear(); })),
            ui.Row("Order by use", "Apps' tiles and the start page's sites by how often and how lately you use them, worked out on this computer. Off: your own order.",
                ui.Switch(s.OrderByUse, on => { s.OrderByUse = on; Save(); _homeTopKey = ""; })),
            // The same choices as in Apps' options (see AppsNowPlaying and AppsNowPlayingStyle).
            ui.Block("Now playing in Apps", "While something plays, Apps shows it above your apps, with bars that follow its sound (measured in the page that plays it; no microphone).",
                ui.Picks<string>([.. NowPlayingStyles.Looks.Select(x => (x.Name, x.About, x.Key))], AppsNowPlaying, v => AppsNowPlaying = v)),
            ui.Block("Player style", "How the player looks. Each style has play, previous, next and the seek line; the same choice is in Apps' options.",
                ui.Picks<string>([.. NowPlayingStyles.All.Select(x => (x.Name, x.About, x.Key))], AppsNowPlayingStyle, v => AppsNowPlayingStyle = v)));

        // Starting and closing: what stays running, and how much memory it keeps (one place for all of it).
        var startup = ui.Card(
            ui.Row("Start Vireo with Windows", "At sign-in only Vireo's small icon by the clock starts (about 10 MB). The browser and Apps open from it, or from the taskbar, when you want them. Windows' Startup apps list shows it as Vireo.",
                ui.Switch(AutoStart.IsOn("", AutoStartKey), on => SetStartWithWindows(on))),
            ui.Row("Keep Apps ready at sign-in", "Apps opens at once after sign-in, for the memory of the page engine (about 100 MB) from the start.",
                ui.Switch(s.KeepAppsReadyAtSignIn, on => { s.KeepAppsReadyAtSignIn = on; Save(); })),
            // Closing never swaps the browser for Apps (see CloseRules).
            ui.Row("When you close the browser", "Free memory: the windows close and give their memory back, your tabs come back next time, and Vireo stays by the clock for Apps and downloads. Keep running: nothing closes, music carries on, it opens again at once. App and private windows always close.",
                ui.Choice<string>([("Free memory, stay by the clock", CloseRules.Free), ("Keep running", CloseRules.Tray), ("Quit Vireo", CloseRules.Quit)],
                    s.CloseAction is CloseRules.Tray or CloseRules.Quit ? s.CloseAction : CloseRules.Free, v => { s.CloseAction = v; Save(); })),
            ui.Row("When something is playing", "As the browser closes with Free memory.",
                ui.Choice<string>([("Ask", "ask"), ("Keep it playing", "keep"), ("Close it", "close")], s.PlayingWhenClosing is "keep" or "close" ? s.PlayingWhenClosing : "ask",
                    v => { s.PlayingWhenClosing = v; Save(); })),
            ui.Row("When you close Apps", "Free memory: it closes for real and opens again in about a second. Keep ready: it opens at once.",
                ui.Choice<string>([("Free memory", "free"), ("Keep ready", "ready")], s.AppsCloseAction == "ready" ? "ready" : "free", v => { s.AppsCloseAction = v; Save(); })),
            ui.Row("Apps and mini mode anywhere", $"{Shortcuts.Tip("Apps", "apps")} and {Shortcuts.Tip("mini mode", "mini")} work from anywhere in Windows. Off: only in Vireo's windows, and other programs keep those keys. The keys can be changed in Shortcuts.",
                ui.Switch(s.GlobalShortcuts, on => { s.GlobalShortcuts = on; Save(); Controls.PrismWidget.RegisterHotkeys(); })));

        var memory = ui.Card(
            ui.Slot("sleep", SleepRow),
            ui.Row("Never sleep these sites", s.KeepAwakeSites.Count == 0 ? "Kept awake whatever happens (mail, chat, music)" : string.Join(", ", s.KeepAwakeSites),
                ui.Button("Choose", ShowKeepAwake)),
            // As on the phone: off pauses videos and music when you leave their tab or minimize the window.
            ui.Row("Keep playing in the background", "Videos and music go on in tabs you leave and while the window is minimized. Off: they pause as soon as you leave them.", ui.Switch(s.BackgroundPlay, on => { s.BackgroundPlay = on; Save(); })),
            // The same switch as in the widget's options (see SleepPutAwayTabs).
            ui.Row("Save memory in mini mode", "Background tabs sleep while you're in mini mode or in the tray. They reload when you open them.",
                ui.Switch(s.SaveRamInMini, on => { s.SaveRamInMini = on; Save(); })));

        var search = ui.Card(
            ui.Row("Search engine", "For what you type in the address bar",
                ui.Choice(SearchEngines.All.Select(e => (e.Name, e.Template)).ToList(), s.SearchTemplate, t => { s.SearchTemplate = t; Save(); })),
            ui.Row("Suggest searches as you type", "Asks your search engine for ideas, which tells it what you type in the address bar. Not used in private windows.", ui.Switch(s.SearchSuggestions, on => { s.SearchSuggestions = on; Save(); })));

        // Default browser: what Windows says now, and the button that asks it.
        var defaultRow = ui.Across(
            ui.Text(DefaultBrowser.IsDefault() ? "Vireo is your default browser" : "Not your default browser yet", 12, color: "Text3", wrap: false).Margin(0, 0, 10, 0),
            ui.Button("Make default", () =>
            {
                try { DefaultBrowser.Register(Environment.ProcessPath!); } catch { /* the registry is locked down: Settings may still list it */ }
                DefaultBrowser.OpenSettings();
            }, "primary").With("h", 30).With("fs", 12).Padding(14, 0, 14, 0)).With("align", "center");
        var yours = ui.Card(
            ui.Block("Default browser", "Web links and pages from other programs open in Vireo. Windows asks you to confirm.", defaultRow),
            ui.Row("Bring your data here", "Bookmarks and history from Chrome, Edge, Firefox and others.", SmallButton(ui, "Import", ShowImport)),
            ui.Row("Extensions", "Add features from an unpacked extension folder or file.", SmallButton(ui, "Manage", ShowExtensions)));

        var about = ui.Card(
            ui.Slot("updates", UpdatesCard),
            ui.Row("Update by itself", "Checks once a day; new versions download quietly and install when you close Vireo. Never asks for administrator rights.", ui.Switch(s.AutoUpdate, on => { s.AutoUpdate = on; Save(); if (on) CheckForUpdatesNow(); })),
            HasWhatsNewPage ? ui.Row("What's new", $"The bigger things in Vireo {WhatsNewPageFor}, shown at work.", ui.Button("Show", () => _ = OpenWhatsNewAsync())) : null,
            ui.Row("The welcome tour", "What Vireo does, with the choices from the first start.", ui.Button("Show", () => _ = OpenWelcomeAsync())),
            ui.Row("Release notes", "Everything that changed, version by version.", ui.Button("Open", () => (Updates ?? new Updater()).OpenReleasePage())),
            ui.Row("Your data", _dataFolder, ui.Muted("")));

        var privacy = ui.Card(
            ui.Row("Tracking prevention", "The engine's own list; Strict can break a few sites",
                ui.Choice<TrackingLevel>([("Off", TrackingLevel.Off), ("Basic", TrackingLevel.Basic), ("Balanced", TrackingLevel.Balanced), ("Strict", TrackingLevel.Strict)], s.Tracking, v => { s.Tracking = v; Save(); })),
            ui.Row("Clean links", "Removes utm_, fbclid, gclid and similar tags that follow you between sites.", ui.Switch(s.StripTrackingParams, on => { s.StripTrackingParams = on; Save(); })),
            ui.Row("Prefer secure connections", "Opens https:// instead of http://. If a site has no secure version you are asked first.", ui.Switch(s.HttpsOnly, on => { s.HttpsOnly = on; Save(); })),
            ui.Row("Hide your network address from calls", "Stops video-call technology from revealing your local address. Applies after a restart.", ui.Switch(s.BlockWebRtcLeak, on => { s.BlockWebRtcLeak = on; Save(); })),
            ui.Row("Offer to save passwords", "The browser engine keeps them (the same password manager Microsoft Edge uses). Never in private windows.", ui.Switch(s.SavePasswords, on => { s.SavePasswords = on; Save(); })),
            ui.Row("Fill in forms", "Names, addresses and similar fields.", ui.Switch(s.FillForms, on => { s.FillForms = on; Save(); })),
            ui.Block("Clear browsing data now", "Removes it from this computer at once.", ui.Slot("clear", ClearButtons)),
            ui.Row("Shred when Vireo closes", "Cookies, site data and the cache go each time Vireo closes. History, bookmarks and downloads stay.", ui.Switch(s.ShredOnExit, on => { s.ShredOnExit = on; Save(); })),
            ui.Row("Clear what Vireo learned", "How often you open each app, your habits (which sites at which hours, and what comes next), the sites already offered as apps, and where you were in pages. History stays (clear it above). Private windows never learn anything.",
                ui.Button("Clear", () => { ClearLearned(); ShowToast("Cleared", "What Vireo learned"); })),
            ui.Row("Forget everything when closing", "Clears history, cookies and site data each time Vireo closes.", ui.Switch(s.ClearDataOnExit, on => { s.ClearDataOnExit = on; Save(); })));

        static string Speed(int kb) => kb == 0 ? "Unlimited" : kb < 1024 ? $"{kb} KB/s" : $"{kb / 1024.0:0.#} MB/s";
        UiNode Folder(string text, Action change) => ui.Across(
            ui.Text(text, 11.5, color: "Text3", mono: true, trim: true).With("maxw", 230).With("hover", text),
            ui.Button("Change", change).Margin(10, 0, 0, 0)).With("align", "center");
        string PrivateText() => s.PrivateDownloadFolder switch
        {
            "" => "Ask on first download",
            Controls.PrivateFolderDialog.SameAsNormal => "Same as normal downloads",
            var p => p,
        };
        var downloads = ui.Card(
            ui.Row("Download buttons on videos and audio", "A button appears on the video or song a page is playing, with its qualities.", ui.Switch(s.PageDownloadButtons, on => { s.PageDownloadButtons = on; Save(); })),
            ui.Row("When to show them", null, ui.Choice<string>([("On hover", "hover"), ("Always", "always")], s.DownloadButtonMode, v => { s.DownloadButtonMode = v; Save(); })),
            ui.Row("Connections per download", "Automatic starts with a few and adds more only while that makes the download faster (up to 16), and never pushes a server that allows fewer.",
                ui.Stepper(s.DownloadConnections, 0, 16, 1, v => v == 0 ? "Automatic" : v.ToString(), v => { s.DownloadConnections = v; Save(); })),
            ui.Row("Downloads at once", null, ui.Stepper(s.MaxActiveDownloads, 1, 8, 1, v => v.ToString(), v => { s.MaxActiveDownloads = v; Save(); })),
            ui.Row("Speed limit", "Shared by all downloads, so the rest of your connection stays free.", ui.Stepper(s.SpeedLimitKBps, 0, 102400, 256, Speed, v => { s.SpeedLimitKBps = v; Save(); })),
            ui.Row("Closing Vireo while downloads run", "Keep downloading leaves only the downloader, by the clock",
                ui.Choice<string>([("Ask", "ask"), ("Keep downloading", "background"), ("Stop them", "stop")], s.CloseWithDownloads, v => { s.CloseWithDownloads = v; Save(); })),
            ui.Block("Save to", null, Folder(s.DownloadFolder, () =>
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = s.DownloadFolder, Title = "Where should downloads go?" };
                if (dialog.ShowDialog(DialogOwner) != true) return;
                s.DownloadFolder = dialog.FolderName;
                Save();
                RefreshSettings();
            })),
            ui.Block("Private window downloads", "Asked once, at the first download in a private window. Vireo keeps no record of what was saved.", Folder(PrivateText(), () =>
            {
                var ask = new Controls.PrivateFolderDialog(DialogOwner, s.DownloadFolder, s.PrivateDownloadFolder);
                ask.ShowDialog();
                if (ask.Choice is null) return;
                s.PrivateDownloadFolder = ask.Choice;
                Save();
                RefreshSettings();
            })));

        var manager = ui.Card(
            ui.Row("Use Vireo as your download manager", "The downloader keeps its icon in the notification area, by the clock, also when the browser is closed (it uses about 35 MB), and tells you when each download is finished.",
                ui.Switch(s.DownloadManager, on => { s.DownloadManager = on; Save(); ApplyDownloadManagerChoices(); })),
            ui.Row("Start Vireo with Windows", "The same switch as in Tabs and memory: at sign-in only the small icon by the clock starts (about 10 MB), ready for downloads.",
                ui.Switch(AutoStart.IsOn("", AutoStartKey), on => SetAutoStart(on))),
            ui.Row("Offer links you copy", "A link to a file copied in another program brings a \"Download this?\" notice by the clock. What you copy is looked at on this computer only and never kept.",
                ui.Switch(s.WatchClipboard, on => { s.WatchClipboard = on; Save(); ApplyDownloadManagerChoices(); })),
            ui.Row("Sort downloads into folders", "Video, Music, Pictures, Documents, Programs and Compressed, inside the download folder. A folder you pick yourself is left as it is.",
                ui.Switch(s.SortByType, on => { s.SortByType = on; Save(); })));

        // The Downloads window and torrents, as decided on the prototype (2026-12-14): when the window opens by itself, torrents
        // on or off, how long a finished torrent shares, its upload limit, no sharing on metered connections, the port, and
        // magnet links from other apps.
        var studioRows = new List<UiNode>
        {
            ui.Row("Open the Downloads window when a download starts", "Big files: 500 MB and up, and every torrent.",
                ui.Choice<string>([("Never", "never"), ("For big files", "big"), ("Always", "always")], s.DownloadsWindowOpen, v => { s.DownloadsWindowOpen = v; Save(); })),
            ui.Row("Torrents", s.Torrents ? "On: magnet links and .torrent files open in Vireo Downloads." : "Off: magnet links and .torrent files are left to other apps.",
                ui.Switch(s.Torrents, on => { s.Torrents = on; Save(); RefreshSettings(); })),
        };
        if (s.Torrents)
        {
            studioRows.Add(ui.Row("After a torrent finishes, share", "Until you have shared as much as you took is fair, and keeps torrents fast for everyone.",
                ui.Choice<string>([("Until 1.0", "even"), ("Until 2.0", "two"), ("For 2 hours", "hours"), ("Don't share", "none")], s.TorrentShare == "hour" ? "hours" : s.TorrentShare, v => { s.TorrentShare = v; Save(); })));
            studioRows.Add(ui.Row("Upload speed limit", "What torrents send to others, so the rest of your connection stays free.",
                ui.Choice<int>([("None", 0), ("1 MB/s", 1024), ("256 KB/s", 256)], s.TorrentUploadKBps, v => { s.TorrentUploadKBps = v; Save(); })));
            studioRows.Add(ui.Row("Don't share on metered connections", "Phone hotspots and capped Wi-Fi.",
                ui.Switch(s.TorrentNotOnMetered, on => { s.TorrentNotOnMetered = on; Save(); })));
            studioRows.Add(ui.Row("Torrent port", "Where other people reach you. Automatic picks a free one each time; set one if your router lets it through.",
                ui.Stepper(s.TorrentPort, 0, 65535, 1, v => v == 0 ? "Automatic" : v.ToString(System.Globalization.CultureInfo.InvariantCulture), v => { s.TorrentPort = v; Save(); })));
            studioRows.Add(ui.Row("Magnet links from other apps", "Windows lets you choose which app opens them; Vireo cannot choose itself. Pick Vireo for magnet links there.",
                ui.Button("Choose in Windows", () =>
                {
                    try { DefaultBrowser.Register(Environment.ProcessPath!); } catch { /* the registry is locked down: Settings may still list it */ }
                    DefaultBrowser.OpenSettings();
                })));
        }
        studioRows.Add(ui.Block("The Downloads window", "Also from the Downloads icon by the clock, the Downloads panel, or Ctrl+Shift+J.",
            ui.Button("Open the Downloads window", () => ShowStudio())));
        var studio = ui.Card([.. studioRows]);

        // Profiles: whose settings these are, where links from other programs open, and the sites kept in a profile.
        var all = Profiles.All();
        var several = all.Count > 1;
        var me = CurrentProfileInfo;
        UiNode? whose = several ? ui.Card(ui.Columns("auto minmax(0, 1fr)",
            ui.Badge(me.Name.Trim().Length > 0 ? me.Name.Trim()[..1].ToUpperInvariant() : "?", me.Color, 30).Margin(0, 0, 12, 0),
            ui.Stack(ui.Text($"{me.Name}'s settings", 13.5, 600),
                ui.Muted("The look, shortcuts, closing, starting with Windows, updates, memory and the downloader are the same in every profile. Everything else here is this profile's own."))
                .With("self", "center")).Margin(14, 12, 14, 12)) : null;
        var linkChoices = new List<(string, string)> { ("Ask", "ask"), ("The one used last", "last") };
        linkChoices.AddRange(all.Select(p => ($"Always {p.Name}", p.Id.Length == 0 ? "-" : p.Id)));
        var rules = SiteRulesNow.All;
        var profilesCard = ui.Card(
            ui.Row("Profiles", "Separate browsers for work and personal: their own sign-ins, history, bookmarks, downloads and apps.", ui.Button("Manage", ShowProfiles)),
            several ? ui.Block("Links from other programs (all profiles)", "A link clicked in another program, for a site with no rule: ask which profile, use the one used last, or always one.",
                ui.Choice<string>(linkChoices, s.LinkProfile, v => { s.LinkProfile = v; Save(); })) : null,
            several && rules.Count > 0 ? ui.Block("Sites kept in a profile (all profiles)", "Links to these sites always open in their profile, from anywhere.",
                ui.Stack([.. rules.Select(r => (UiNode?)ui.Columns("minmax(0, 1fr) auto auto",
                    ui.Text(r.Site, 12.5).With("self", "center"),
                    ui.Text(Profiles.Find(r.Profile).Name, 12.5, color: "Text2").With("self", "center").Margin(0, 0, 10, 0),
                    ui.IconButton(0xE711, () => { SiteRulesNow.Set(r.Site, null); PostSettings(); }, $"Stop keeping {r.Site} in {Profiles.Find(r.Profile).Name}", size: 28, glyphSize: 12)))])) : null);

        return
        [
            ("Look", "", whose is null ? [looks] : [whose, looks]), // Vireo's own icons (the eye)
            ("Privacy and blocking", "", [BlockingCard(ui), privacy]),
            ("History and suggestions", "\uE81C", HistorySettingsCards(ui)),
            ("Search", "", [search]),
            ("Downloads", "", [downloads, studio, manager]),
            ("Tabs and memory", "", [tabs, startup, memory]),
            ("Browser", "", [yours]),
            ("Profiles", "", [profilesCard]),
            ("Shortcuts", "", [ui.Slot("shortcuts", ShortcutCards)]),
            ("About", "", [about]),
        ];
    }

    /// <summary>The old rows' small outlined button (30 tall, 14 px in, 12 px words).</summary>
    private static UiNode SmallButton(Ui ui, string text, Action click) => ui.Button(text, click);

    // ---- Clear browsing data now ----

    private readonly HashSet<string> _clearing = [];

    /// <summary>One button per kind of data (28 tall, 12 px words, 6 apart); each is off while its data is being removed.</summary>
    private UiNode? ClearButtons(Ui ui)
    {
        UiNode Clear(string label, string what) => ui.Button(label, async () =>
        {
            // Each asks first, saying what goes (a click alone never deletes anything).
            var (title, text, yes) = what switch
            {
                "history" => ("Clear all history?", "Every page this profile visited is forgotten, and what Vireo learned from it. Bookmarks stay. This cannot be undone.", "Clear history"),
                "cache" => ("Clear the cache?", "Pictures and files that sites keep to load faster are removed. You stay signed in; pages may load a little slower the first time.", "Clear cache"),
                "passwords" => ("Delete every saved password?", "Vireo forgets all the passwords it saved, for every site. This cannot be undone.", "Delete passwords"),
                _ => ("Clear cookies and site data?", "You will be signed out of every site, and what sites stored on this computer goes. This cannot be undone.", "Clear and sign out"),
            };
            if (!Controls.AskDialog.Ask(DialogOwner, title, text, yes)) return;
            if (!_clearing.Add(what)) return;
            RedrawSettings("clear");
            try { await ClearBrowsingDataAsync(what); }
            finally { _clearing.Remove(what); RedrawSettings("clear"); }
            ShowToast("Cleared", label, null);
        }, disabled: _clearing.Contains(what)).Margin(0, 0, 6, 6);
        return ui.Across(Clear("History", "history"), Clear("Cookies and site data", "cookies"), Clear("Cache", "cache"), Clear("Passwords", "passwords"))
            .With("wrap", true).Margin(0, 4, 0, 0);
    }

    // ---- About: Vireo's own card ----

    /// <summary>
    /// Vireo itself: its version, what the updater is doing, one button; when a new version is out its notes sit under it
    /// (from the release: headings, points, bold and code), folded to a few lines with "All notes".
    /// </summary>
    private UiNode? UpdatesCard(Ui ui)
    {
        var u = s_updater;
        var current = Updater.Label(Updater.Current);
        var latest = u?.Latest;
        var (title, sub, action) = u?.State switch
        {
            null or UpdateState.Idle => ($"Vireo {current}", "Checked automatically, once a day", "Check now"),
            UpdateState.Checking => ($"Vireo {current}", "Checking…", "Check now"),
            UpdateState.UpToDate => ($"Vireo {current}", $"Up to date{(u.LastChecked is { } at ? $" · checked {(at.Date == DateTime.Today ? "today" : at.ToString("d MMM"))} at {at:HH:mm}" : "")}", "Check now"),
            UpdateState.Available => ($"Vireo {latest?.Label} is out", $"You have {current}{(latest?.InstallerSize > 0 ? $" · {Format.Bytes(latest.InstallerSize)}" : "")}{(u.Error is { } e ? $" · {e}" : "")}", "Download"),
            UpdateState.Downloading => ($"Downloading {latest?.Label}", $"{u.Progress}% · checked against its published checksum", "Download"),
            UpdateState.Ready => ($"Vireo {latest?.Label} is ready", "Installs when you close Vireo, or now (your tabs come back)", "Restart to update"),
            _ => ($"Vireo {current}", u.Error ?? "Could not check", "Try again"),
        };
        var primary = u?.State is UpdateState.Available or UpdateState.Ready;
        var downloading = u?.State == UpdateState.Downloading;
        var mark = ui.Frame(ui.Image(App.WindowsTheme ? "vireo-grey-mark.svg" : "vireo-mark.svg", 22).With("self", "center"), radius: 12, fill: "Surface3")
            .With("w", 40).With("h", 40).With("justify", "center");
        var head = ui.Columns("auto minmax(0,1fr) auto",
            mark,
            ui.Stack(ui.Text(title, 15, 600, trim: true), ui.Muted(sub).Margin(0, 2, 0, 0)).Margin(14, 0, 14, 0),
            downloading ? null : ui.Button(action, () =>
            {
                if (s_updater is { State: UpdateState.Ready }) { RestartToUpdate(); return; }
                if (s_updater is { State: UpdateState.Available }) { _ = s_updater.RunAsync(download: true); return; }
                CheckForUpdatesNow();
            }, primary ? "primary" : "secondary", disabled: u?.State is UpdateState.Checking).With("h", 36).With("fs", 13).Padding(14, 0, 14, 0)).Margin(14, 12, 12, 12);
        var meter = downloading ? ui.Bar(Math.Clamp(u!.Progress, 0, 100) / 100.0, "Accent").Margin(16, 0, 16, 14) : null;
        UiNode? notes = null;
        if (u?.State is UpdateState.Available or UpdateState.Downloading or UpdateState.Ready && latest is { Notes.Length: > 0 })
        {
            var blocks = new List<UiNode>();
            foreach (var b in ReleaseNotes.Parse(latest!.Notes, ReleaseNotes.Platform.Desktop))
            {
                var spans = b.Spans.Select(x => (x.Text, x.Bold || b.Kind == ReleaseNotes.Kind.Heading, x.Code)).ToList();
                if (b.Kind == ReleaseNotes.Kind.Heading) blocks.Add(ui.Rich(spans).Margin(0, 12, 0, 2));
                else if (b.Kind == ReleaseNotes.Kind.Paragraph) blocks.Add(ui.Rich(spans, color: "Text2").Margin(0, 6, 0, 0));
                else blocks.Add(ui.Columns("14px minmax(0,1fr)", ui.Text("•", 13, color: "Text3", lineHeight: 19), ui.Rich(spans)).With("align", "start").Margin(0, 3, 0, 0));
            }
            notes = ui.Stack(
                ui.Rule().Margin(-16, 0, -16, 4),
                ui.Fold(150, "All notes", "Fewer notes", [.. blocks])).Margin(16, 0, 16, 14);
        }
        return ui.Stack(head, meter, notes);
    }
}
