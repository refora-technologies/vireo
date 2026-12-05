using System.Windows;
using System.Windows.Controls;
using Vireo.Services;

namespace Vireo;

// The panels that open in the drawer.
public partial class MainWindow
{
    private SuspensionSettings? _suspensionOverride;

    /// <summary>How long a hidden tab waits before it sleeps and before it is freed. Zero in settings means automatic.</summary>
    public SuspensionSettings Suspension
    {
        get => _suspensionOverride ?? FromSettings();
        set => _suspensionOverride = value;
    }

    private SuspensionSettings FromSettings()
    {
        var auto = SuspensionPolicy.ForMemory(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
        var sleep = _settings.SleepAfterSeconds > 0 ? TimeSpan.FromSeconds(_settings.SleepAfterSeconds) : auto.SuspendAfter;
        var free = _settings.FreeAfterMinutes > 0 ? TimeSpan.FromMinutes(_settings.FreeAfterMinutes) : auto.DiscardAfter;
        return new SuspensionSettings(sleep, free, _settings.SleepHiddenTabs);
    }

    private Button PanelButton(string text, Action open)
    {
        var b = new Button { Style = (Style)FindResource("SecondaryButton"), Content = text };
        b.Click += (_, _) => open();
        return b;
    }

    private Button ExtensionsButton()
    {
        var b = new Button { Style = (Style)FindResource("SecondaryButton"), Content = "Manage…", Height = 30, Padding = new Thickness(14, 0, 14, 0), FontSize = 12 };
        b.Click += (_, _) => ShowExtensions();
        return b;
    }

    /// <summary>Where "start with Windows" is written: Windows' Run key, or a key of their own for tests.</summary>
    internal static string AutoStartKey = AutoStart.DefaultRunKey;

    private bool SetAutoStart(bool on) => Environment.ProcessPath is { } exe && AutoStart.Set(on, exe, App.ProfileId, AutoStartKey);

    /// <summary>
    /// "Use Vireo for downloads" from the welcome page: the downloader stays in the notification area, starts with Windows,
    /// and offers copied links; off undoes all three.
    /// </summary>
    internal void UseAsDownloadManager(bool on)
    {
        _settings.DownloadManager = on;
        _settings.WatchClipboard = on;
        _settings.Commit();
        SetAutoStart(on);
        ApplyDownloadManagerChoices();
    }

    /// <summary>Settings, section by section: its name, its icon in the list on the left, and its cards of rows.</summary>
    private List<(string Name, string Glyph, FrameworkElement[] Cards)> SettingsSections()
    {
        void Save() => _settings.Commit();
        var s = _settings;

        // The look (as on the phone): it is set when Vireo starts, so a change offers a restart (the tabs come back).
        var looks = UiKit.Card(
            UiKit.Row("Look", "Light or dark for Vireo itself. Black: pure black behind everything, for screens that turn black off",
                UiKit.Choice<string>([("Follow Windows", "system"), ("Light", "light"), ("Dark", "dark"), ("Black", "black")], s.Look is "light" or "dark" or "black" ? s.Look : "system", v =>
                {
                    if (s.Look == v) return;
                    s.Look = v; Save();
                    if (App.LookFor(v) != App.CurrentLook) ShowToast("The new look needs a restart", "", null, actions: [("Restart now", RestartForLook)]);
                })),
            // The colour theme: Vireo's own teal, or Windows' accent colour with Mica and greys (Chethiya's Spectra look).
            UiKit.Row("Colour theme", Native.CanUseMica ? "Teal: Vireo's own colours. Grey: neutral greys with frosted glass, and the black-and-white bird" : "Teal: Vireo's own colours. Grey: neutral greys and the black-and-white bird",
                UiKit.Choice<string>([("Teal", "vireo"), ("Grey", "windows")], s.ColorTheme == "windows" ? "windows" : "vireo", v =>
                {
                    if (s.ColorTheme == v) return;
                    s.ColorTheme = v; Save();
                    if ((v == "windows") != App.WindowsTheme) ShowToast("The new colours need a restart", "", null, actions: [("Restart now", RestartForLook)]);
                })),
            UiKit.Row("Dark pages", "Sites that have a dark look show it", UiKit.Switch(s.DarkPages, on => { s.DarkPages = on; Save(); })),
            UiKit.Row("Hide the top bar", $"It slides away while you are in the page and slides down over it when you rest the pointer near the top, or with Alt{(Shortcuts.Label("address") is { Length: > 0 } a ? " or " + a : "")}. The page never moves.", UiKit.Switch(s.HideTopBar, on => { s.HideTopBar = on; Save(); ApplyBarModeEverywhere(); })),
            UiKit.Row("Hide the top bar in app windows", "Installed sites and apps opened from Apps get the whole window.", UiKit.Switch(s.HideTopBarInApps, on => { s.HideTopBarInApps = on; Save(); ApplyBarModeEverywhere(); })),
            UiKit.Row("Smooth scrolling", "The mouse wheel glides and settles softly, in every tab and every box that scrolls (a touchpad keeps its own)",
                UiKit.Choice<string>([("Soft", "zen"), ("Quick", "quick"), ("Off", "off")], s.SmoothScroll is "quick" or "off" ? s.SmoothScroll : "zen",
                    v => { s.SmoothScroll = v; Save(); ApplySmoothScrollEverywhere(); })),
            UiKit.Row("Show scrollbars", "Off: pages and Vireo show none; the wheel, touchpad and touch still scroll.", UiKit.Switch(s.ShowScrollbars, on => { s.ShowScrollbars = on; Save(); ApplyScrollbarsEverywhere(); })),
            UiKit.Row("Bookmarks bar", "Under the toolbar, with your folders",
                UiKit.Choice<string>([("On the start page", "start"), ("Always", "always"), ("Off", "off")], s.BookmarksBar, v => { s.BookmarksBar = v; Save(); UpdateBookmarksBar(); })));

        var tabs = UiKit.Card(
            UiKit.Row("Where the tabs go", "Left and right make a list that can fold to icons",
                UiKit.Choice<TabSide>([("Top", TabSide.Top), ("Bottom", TabSide.Bottom), ("Left", TabSide.Left), ("Right", TabSide.Right)], s.TabSide, SetTabSide)),
            // The same three choices as the phone. Your other tabs wait, using no memory, until you click them.
            UiKit.Row("When Vireo opens", "Your other tabs wait, using no memory",
                UiKit.Choice<string>([("Where you left off", "last"), ("New tab", "new"), ("Start fresh", "fresh")],
                    !s.RestoreTabs ? "fresh" : s.OpenWith == "new" ? "new" : "last",
                    v => { s.RestoreTabs = v != "fresh"; s.OpenWith = v == "new" ? "new" : "last"; Save(); if (v == "fresh") SessionStore.Delete(SessionPath); })),
            UiKit.Row("Fold the side list to icons", "Only when tabs are on the left or right.", UiKit.Switch(s.VerticalCollapsed, on =>
            {
                if (s.VerticalCollapsed != on) OnCollapseTabs(this, new RoutedEventArgs());
            })),
            UiKit.Row("Shred animation", "How your tabs go when you shred them in All tabs",
                UiKit.Choice<string>([("Bubble", "bubble"), ("Ribbons", "ribbons"), ("Into the button", "button"), ("Slash", "slash"), ("Cross-cut", "crosscut")],
                    Controls.ShredMotion.Kinds.Contains(s.ShredMotion) ? s.ShredMotion : "bubble", v => { s.ShredMotion = v; Save(); })),
            UiKit.Row("Remember where you were in pages", "Tabs come back scrolled where you left them, and a video you reopen carries on from where you stopped. Kept on this computer only, never for private windows.",
                UiKit.Switch(s.RememberPlaces, on => { s.RememberPlaces = on; Save(); if (!on) s_places?.Clear(); })),
            UiKit.Row("Order by use", "Apps' tiles and the start page's sites by how often and how lately you use them, worked out on this computer. Off: your own order.",
                UiKit.Switch(s.OrderByUse, on => { s.OrderByUse = on; Save(); _homeTopKey = ""; })));

        // Starting and closing: what stays running, and how much memory it keeps (one place for all of it).
        var startup = UiKit.Card(
            UiKit.Row("Start Vireo with Windows", "At sign-in only Vireo's small icon by the clock starts (about 10 MB). The browser and Apps open from it, or from the taskbar, when you want them. Windows' Startup apps list shows it as Vireo.",
                UiKit.Switch(AutoStart.IsOn(App.ProfileId, AutoStartKey), on => SetStartWithWindows(on))),
            UiKit.Row("Keep Apps ready at sign-in", "Apps opens at once after sign-in, for the memory of the page engine (about 100 MB) from the start.",
                UiKit.Switch(s.KeepAppsReadyAtSignIn, on => { s.KeepAppsReadyAtSignIn = on; Save(); })),
            // Closing never swaps the browser for Apps (see CloseRules).
            UiKit.Row("When you close the browser", "Free memory: the windows close and give their memory back, your tabs come back next time, and Vireo stays by the clock for Apps and downloads. Keep running: nothing closes, music carries on, it opens again at once. App and private windows always close.",
                UiKit.Choice<string>([("Free memory, stay by the clock", CloseRules.Free), ("Keep running", CloseRules.Tray), ("Quit Vireo", CloseRules.Quit)],
                    s.CloseAction is CloseRules.Tray or CloseRules.Quit ? s.CloseAction : CloseRules.Free, v => { s.CloseAction = v; Save(); })),
            UiKit.Row("When something is playing", "As the browser closes with Free memory.",
                UiKit.Choice<string>([("Ask", "ask"), ("Keep it playing", "keep"), ("Close it", "close")], s.PlayingWhenClosing is "keep" or "close" ? s.PlayingWhenClosing : "ask",
                    v => { s.PlayingWhenClosing = v; Save(); })),
            UiKit.Row("When you close Apps", "Free memory: it closes for real and opens again in about a second. Keep ready: it opens at once.",
                UiKit.Choice<string>([("Free memory", "free"), ("Keep ready", "ready")], s.AppsCloseAction == "ready" ? "ready" : "free", v => { s.AppsCloseAction = v; Save(); })),
            UiKit.Row("Apps and mini mode anywhere", $"{Shortcuts.Tip("Apps", "apps")} and {Shortcuts.Tip("mini mode", "mini")} work from anywhere in Windows. Off: only in Vireo's windows, and other programs keep those keys. The keys can be changed in Shortcuts.",
                UiKit.Switch(s.GlobalShortcuts, on => { s.GlobalShortcuts = on; Save(); Controls.PrismWidget.RegisterHotkeys(); })));

        var memory = UiKit.Card(
            UiKit.Row("Put hidden tabs to sleep", "A sleeping tab uses no processor time and wakes at once.", UiKit.Switch(s.SleepHiddenTabs, on => { s.SleepHiddenTabs = on; Save(); })),
            // As on the phone: off pauses videos and music when you leave their tab or minimize the window.
            UiKit.Row("Keep playing in the background", "Videos and music go on in tabs you leave and while the window is minimized. Off: they pause as soon as you leave them.", UiKit.Switch(s.BackgroundPlay, on => { s.BackgroundPlay = on; Save(); })),
            UiKit.Row("Sleep after", "Automatic picks 30 seconds, or 10 on a low-memory computer.",
                UiKit.Stepper(s.SleepAfterSeconds, 0, 600, 10, v => v == 0 ? "Automatic" : $"{v} seconds", v => { s.SleepAfterSeconds = v; Save(); })),
            UiKit.Row("Free completely after", "Frees the page from memory. Its title and address are kept.",
                UiKit.Stepper(s.FreeAfterMinutes, 0, 120, 1, v => v == 0 ? "Automatic" : $"{v} minutes", v => { s.FreeAfterMinutes = v; Save(); })),
            UiKit.Row("Memory saver", "Above this much memory for pages, the tabs you have not looked at for longest are freed first. Never the tab on screen, one playing sound or a pinned one. The menu shows what the pages use now.",
                UiKit.Stepper(s.MemoryBudgetMB, 0, 16384, 512, v => v == 0 ? "Off" : v < 1024 ? $"{v} MB" : $"{v / 1024.0:0.#} GB", v => { s.MemoryBudgetMB = v; Save(); })),
            // The same switch as in the widget's options (see SleepPutAwayTabs).
            UiKit.Row("Save memory in mini mode", "Background tabs sleep while you're in mini mode or in the tray. They reload when you open them.",
                UiKit.Switch(s.SaveRamInMini, on => { s.SaveRamInMini = on; Save(); })));

        var search = UiKit.Card(
            UiKit.Row("Search engine", "For what you type in the address bar",
                UiKit.Choice(SearchEngines.All.Select(e => (e.Name, e.Template)).ToList(), s.SearchTemplate, t => { s.SearchTemplate = t; Save(); })),
            UiKit.Row("Suggest searches as you type", "Asks your search engine for ideas, which tells it what you type in the address bar. Not used in private windows.", UiKit.Switch(s.SearchSuggestions, on => { s.SearchSuggestions = on; Save(); })));

        var status = new TextBlock { FontSize = 12, Foreground = UiKit.Brush("Text3"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        void ShowDefaultStatus() => status.Text = DefaultBrowser.IsDefault() ? "Vireo is your default browser" : "Not your default browser yet";
        ShowDefaultStatus();
        var makeDefault = new Button { Style = (Style)FindResource("PrimaryButton"), Content = "Make default…", Height = 30, Padding = new Thickness(14, 0, 14, 0), FontSize = 12 };
        makeDefault.Click += (_, _) =>
        {
            try { DefaultBrowser.Register(Environment.ProcessPath!); } catch { /* the registry is locked down: Settings may still list it */ }
            DefaultBrowser.OpenSettings();
        };
        var defaultRow = new StackPanel { Orientation = Orientation.Horizontal };
        defaultRow.Children.Add(status);
        defaultRow.Children.Add(makeDefault);
        var import = new Button { Style = (Style)FindResource("SecondaryButton"), Content = "Import…", Height = 30, Padding = new Thickness(14, 0, 14, 0), FontSize = 12 };
        import.Click += (_, _) => ShowImport();
        var yours = UiKit.Card(
            UiKit.Block("Default browser", "Web links and pages from other programs open in Vireo. Windows asks you to confirm.", defaultRow),
            UiKit.Row("Bring your data here", "Bookmarks and history from Chrome, Edge, Firefox and others.", import),
            UiKit.Row("Extensions", "Add features from an unpacked extension folder or file.", ExtensionsButton()),
            UiKit.Row("Profiles", "Separate browsers for work and personal: their own sign-ins, history and settings.", PanelButton("Manage…", ShowProfiles)));

        var about = UiKit.Card(
            UpdatesRow(),
            UiKit.Row("Update by itself", "Checks once a day; new versions download quietly and install when you close Vireo. Never asks for administrator rights.", UiKit.Switch(s.AutoUpdate, on => { s.AutoUpdate = on; Save(); if (on) CheckForUpdatesNow(); })),
            UiKit.Row("Release notes", "Everything that changed, version by version.", PanelButton("Open", () => (Updates ?? new Services.Updater()).OpenReleasePage())),
            UiKit.Row("Your data", _dataFolder, UiKit.Muted("")));

        var privacy = UiKit.Card(
            UiKit.Row("Tracking prevention", "The engine's own list; Strict can break a few sites",
                UiKit.Choice<TrackingLevel>([("Off", TrackingLevel.Off), ("Basic", TrackingLevel.Basic), ("Balanced", TrackingLevel.Balanced), ("Strict", TrackingLevel.Strict)], s.Tracking, v => { s.Tracking = v; Save(); })),
            UiKit.Row("Clean links", "Removes utm_, fbclid, gclid and similar tags that follow you between sites.", UiKit.Switch(s.StripTrackingParams, on => { s.StripTrackingParams = on; Save(); })),
            UiKit.Row("Prefer secure connections", "Opens https:// instead of http://. If a site has no secure version you are asked first.", UiKit.Switch(s.HttpsOnly, on => { s.HttpsOnly = on; Save(); })),
            UiKit.Row("Hide your network address from calls", "Stops video-call technology from revealing your local address. Applies after a restart.", UiKit.Switch(s.BlockWebRtcLeak, on => { s.BlockWebRtcLeak = on; Save(); })),
            UiKit.Row("Offer to save passwords", "The browser engine keeps them (the same password manager Microsoft Edge uses). Never in private windows.", UiKit.Switch(s.SavePasswords, on => { s.SavePasswords = on; Save(); })),
            UiKit.Row("Fill in forms", "Names, addresses and similar fields.", UiKit.Switch(s.FillForms, on => { s.FillForms = on; Save(); })),
            UiKit.Block("Clear browsing data now", "Removes it from this computer at once.", ClearButtons()),
            UiKit.Row("Shred when Vireo closes", "Cookies, site data and the cache go each time Vireo closes. History, bookmarks and downloads stay.", UiKit.Switch(s.ShredOnExit, on => { s.ShredOnExit = on; Save(); })),
            UiKit.Row("Clear what Vireo learned", "How often you open each app, your habits (which sites at which hours, and what comes next), the sites already offered as apps, and where you were in pages. History stays (clear it above). Private windows never learn anything.",
                PanelButton("Clear", () => { ClearLearned(); ShowToast("Cleared", "What Vireo learned"); })),
            UiKit.Row("Forget everything when closing", "Clears history, cookies and site data each time Vireo closes.", UiKit.Switch(s.ClearDataOnExit, on => { s.ClearDataOnExit = on; Save(); })));

        static string Speed(int kb) => kb == 0 ? "Unlimited" : kb < 1024 ? $"{kb} KB/s" : $"{kb / 1024.0:0.#} MB/s";
        var folder = new TextBlock { Text = s.DownloadFolder, FontSize = 11.5, FontFamily = UiKit.Mono, Foreground = UiKit.Brush("Text3"), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 230, VerticalAlignment = VerticalAlignment.Center, ToolTip = s.DownloadFolder };
        var change = new Button { Style = (Style)FindResource("SecondaryButton"), Content = "Change…", Margin = new Thickness(10, 0, 0, 0) };
        change.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = s.DownloadFolder, Title = "Where should downloads go?" };
            if (dialog.ShowDialog(this) != true) return;
            s.DownloadFolder = dialog.FolderName;
            folder.Text = s.DownloadFolder;
            Save();
        };
        var where = new StackPanel { Orientation = Orientation.Horizontal };
        where.Children.Add(folder);
        where.Children.Add(change);

        string PrivateText() => s.PrivateDownloadFolder switch
        {
            "" => "Ask on first download",
            Controls.PrivateFolderDialog.SameAsNormal => "Same as normal downloads",
            var p => p,
        };
        var privateFolder = new TextBlock { Text = PrivateText(), FontSize = 11.5, FontFamily = UiKit.Mono, Foreground = UiKit.Brush("Text3"), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 230, VerticalAlignment = VerticalAlignment.Center, ToolTip = PrivateText() };
        var privateChange = new Button { Style = (Style)FindResource("SecondaryButton"), Content = "Change…", Margin = new Thickness(10, 0, 0, 0) };
        privateChange.Click += (_, _) =>
        {
            var ask = new Controls.PrivateFolderDialog(this, s.DownloadFolder, s.PrivateDownloadFolder);
            ask.ShowDialog();
            if (ask.Choice is null) return;
            s.PrivateDownloadFolder = ask.Choice;
            privateFolder.Text = PrivateText();
            privateFolder.ToolTip = PrivateText();
            Save();
        };
        var privateWhere = new StackPanel { Orientation = Orientation.Horizontal };
        privateWhere.Children.Add(privateFolder);
        privateWhere.Children.Add(privateChange);

        var downloads = UiKit.Card(
            UiKit.Row("Download buttons on videos and audio", "A button appears on the video or song a page is playing, with its qualities.", UiKit.Switch(s.PageDownloadButtons, on => { s.PageDownloadButtons = on; Save(); })),
            UiKit.Row("When to show them", null, UiKit.Choice<string>([("On hover", "hover"), ("Always", "always")], s.DownloadButtonMode, v => { s.DownloadButtonMode = v; Save(); })),
            UiKit.Row("Connections per download", "Automatic starts with a few and adds more only while that makes the download faster (up to 16), and never pushes a server that allows fewer.",
                UiKit.Stepper(s.DownloadConnections, 0, 16, 1, v => v == 0 ? "Automatic" : v.ToString(), v => { s.DownloadConnections = v; Save(); })),
            UiKit.Row("Downloads at once", null, UiKit.Stepper(s.MaxActiveDownloads, 1, 8, 1, v => v.ToString(), v => { s.MaxActiveDownloads = v; Save(); })),
            UiKit.Row("Speed limit", "Shared by all downloads, so the rest of your connection stays free.", UiKit.Stepper(s.SpeedLimitKBps, 0, 102400, 256, Speed, v => { s.SpeedLimitKBps = v; Save(); })),
            UiKit.Row("Closing Vireo while downloads run", "Keep downloading leaves only the downloader, by the clock",
                UiKit.Choice<string>([("Ask", "ask"), ("Keep downloading", "background"), ("Stop them", "stop")], s.CloseWithDownloads, v => { s.CloseWithDownloads = v; Save(); })),
            UiKit.Block("Save to", null, where),
            UiKit.Block("Private window downloads", "Asked once, at the first download in a private window. Vireo keeps no record of what was saved.", privateWhere));

        var manager = UiKit.Card(
            UiKit.Row("Use Vireo as your download manager", "The downloader keeps its icon in the notification area, by the clock, also when the browser is closed (it uses about 35 MB), and tells you when each download is finished.",
                UiKit.Switch(s.DownloadManager, on => { s.DownloadManager = on; Save(); ApplyDownloadManagerChoices(); })),
            UiKit.Row("Start Vireo with Windows", "The same switch as in Tabs and memory: at sign-in only the small icon by the clock starts (about 10 MB), ready for downloads.",
                UiKit.Switch(AutoStart.IsOn(App.ProfileId, AutoStartKey), on => SetAutoStart(on))),
            UiKit.Row("Offer links you copy", "A link to a file copied in another program brings a \"Download this?\" notice by the clock. What you copy is looked at on this computer only and never kept.",
                UiKit.Switch(s.WatchClipboard, on => { s.WatchClipboard = on; Save(); ApplyDownloadManagerChoices(); })),
            UiKit.Row("Sort downloads into folders", "Video, Music, Pictures, Documents, Programs and Compressed, inside the download folder. A folder you pick yourself is left as it is.",
                UiKit.Switch(s.SortByType, on => { s.SortByType = on; Save(); })));

        return
        [
            ("Look", "\uF004", [looks]),
            ("Privacy and blocking", "\uEA18", [BlockingCard(), privacy]),
            ("Search", "\uE721", [search]),
            ("Downloads", "\uE896", [downloads, manager]),
            ("Tabs and memory", "\uF00E", [tabs, startup, memory]),
            ("Browser", "\uE774", [yours]),
            ("Shortcuts", "\uE765", ShortcutCards()),
            ("About", "\uE713", [about]),
        ];
    }

}
