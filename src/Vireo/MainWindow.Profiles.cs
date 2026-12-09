using System.IO;
using System.Windows;
using System.Windows.Media;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Profiles: separate browsers for separate parts of life (work, personal, a shared family PC...).
public partial class MainWindow
{
    internal Profile CurrentProfileInfo => Profile.Info;

    /// <summary>
    /// The toolbar and the window's title say whose browser this is. With two or more profiles the window wears the profile's
    /// colour (a band on top, a light tint) and its name; with one it looks as it always did.
    /// </summary>
    internal void ShowProfile()
    {
        var p = CurrentProfileInfo;
        var several = Profiles.All().Count > 1;
        _bar.ProfileInitial = p.Name.Length > 0 ? p.Name[..1].ToUpperInvariant() : "?";
        _bar.ProfileColor = several ? p.Color : Css(UiKit.Brush("Surface3"));
        _bar.ProfileInk = several ? "#0A0D0C" : Css((Color)ColorConverter.ConvertFromString(p.Color));
        _bar.ProfileName = several ? p.Name : null;
        _bar.ProfileBand = several && !_private ? p.Color : null;
        _bar.ProfileTip = $"Profile: {p.Name}";
        QueueToolbar();
        if (!_private && !IsApp) Title = several || Profile.Id.Length > 0 ? $"Vireo — {p.Name}" : "Vireo";
        if (!_private) ShowTaskbarIdentity(several);
    }

    /// <summary>
    /// The taskbar says whose window it is: with two or more profiles each window's button carries its profile's dot, and a
    /// profile other than the first gets a taskbar group of its own (its pinned button opens that profile). The first profile
    /// keeps Vireo's own identity, so pins made before stay.
    /// </summary>
    private void ShowTaskbarIdentity(bool several)
    {
        if (Handle == IntPtr.Zero) return;
        var p = CurrentProfileInfo;
        // One letter only: a profile with its own taskbar group has the dot drawn into its icon; the first profile (Vireo's
        // own icon) and app windows carry it as the button's overlay.
        var own = !IsApp && !Profile.IsDefault;
        Host.Taskbar.SetOverlay(Handle, several && !own ? Host.Taskbar.Dot(p.Color, p.Name) : null, several && !own ? $"Profile: {p.Name}" : null);
        if (!own || Environment.ProcessPath is not { } exe) return;
        var ico = Host.Taskbar.IconFile(Path.Combine(Core.ProfileContext.Default.Folder, ".vireo", "profile-icons"), Profile.Id, p.Color, p.Name, App.IconPath);
        Services.Shell.SetWindowIdentity(Handle, TaskbarId(Profile.Id), $"\"{exe}\" --profile {Profile.Id}", $"Vireo - {p.Name}", ico is null ? null : ico + ",0");
        if (ico is not null) SetIcon(ico);
    }

    /// <summary>The taskbar identity of a profile's browser windows (the first profile has Vireo's own).</summary>
    internal static string? TaskbarId(string profileId) => profileId.Length == 0 ? null : $"Vireo.Profile.{profileId}";

    /// <summary>A profile was added, removed, renamed or recoloured: every window shows it.</summary>
    internal static void ShowProfileEverywhere()
    {
        foreach (var w in s_windows.Concat(s_apps).Concat(s_privates).ToList()) w.ShowProfile();
        Controls.PrismWidget.ProfilesChanged();
        ShowJumpList();
    }

    /// <summary>
    /// Right-clicking Vireo on the taskbar: "New window" and "New private window" (in the profile used last), and with two or
    /// more profiles "Open as Work" for each.
    /// </summary>
    internal static void ShowJumpList()
    {
        if (SelfTesting || Environment.ProcessPath is not { } exe) return;
        try
        {
            var list = new System.Windows.Shell.JumpList { ShowFrequentCategory = false, ShowRecentCategory = false };
            var grey = Path.Combine(AppContext.BaseDirectory, "Assets", "vireo-grey.ico");
            list.JumpItems.Add(new System.Windows.Shell.JumpTask { Title = "New window", Description = "A new Vireo window", ApplicationPath = exe, Arguments = "--new-window", IconResourcePath = exe });
            list.JumpItems.Add(new System.Windows.Shell.JumpTask { Title = "New private window", Description = "Nothing is kept after it closes", ApplicationPath = exe, Arguments = "--private",
                IconResourcePath = File.Exists(grey) ? grey : exe });
            var all = Profiles.All();
            if (all.Count > 1)
                foreach (var p in all)
                    list.JumpItems.Add(new System.Windows.Shell.JumpTask
                    {
                        CustomCategory = "Profiles",
                        Title = $"Open as {p.Name}",
                        Description = $"A window of the {p.Name} profile",
                        ApplicationPath = exe,
                        Arguments = $"--profile {(p.Id.Length == 0 ? "-" : p.Id)}",
                        IconResourcePath = Host.Taskbar.IconFile(Path.Combine(Core.ProfileContext.Default.Folder, ".vireo", "profile-icons"), p.Id, p.Color, p.Name, App.IconPath) ?? exe,
                    });
            System.Windows.Shell.JumpList.SetJumpList(Application.Current, list);
            list.Apply();
            // A profile with a taskbar group of its own has the same tasks there, for that profile.
            foreach (var p in all.Where(p => p.Id.Length > 0))
            {
                var ico = Host.Taskbar.IconFile(Path.Combine(Core.ProfileContext.Default.Folder, ".vireo", "profile-icons"), p.Id, p.Color, p.Name, App.IconPath) ?? exe;
                Services.Shell.SetJumpList(TaskbarId(p.Id)!, [
                    ("New window", $"--profile {p.Id} --new-window", ico),
                    ("New private window", $"--profile {p.Id} --private", File.Exists(grey) ? grey : exe)]);
            }
        }
        catch (Exception e) { App.Log("Jump list", e); }
    }

    private void OnProfiles(object sender, RoutedEventArgs e) => ShowProfileMenu();

    /// <summary>"2 windows open", "1 window", "Not open": what of a profile is open now.</summary>
    private static string OpenIn(Profile p, bool long_ = false)
    {
        var n = s_windows.Count(w => w.Profile.Id == p.Id);
        var apps = s_apps.Count(w => w.Profile.Id == p.Id);
        if (n == 0 && apps == 0) return "Not open";
        var parts = new List<string>();
        if (n > 0) parts.Add(n == 1 ? "1 window" : $"{n} windows");
        if (apps > 0) parts.Add(apps == 1 ? "1 app" : $"{apps} apps");
        return string.Join(" · ", parts) + (long_ ? " open" : "");
    }

    /// <summary>
    /// The profile button's menu: whose browser this is (in one sentence), the other profiles with what is open in them, moving
    /// the tab to another profile, a private window, adding a profile and managing them.
    /// </summary>
    internal void ShowProfileMenu()
    {
        var all = Profiles.All();
        var me = all.FirstOrDefault(p => p.Id == Profile.Id) ?? Profile.Info;
        var others = all.Where(p => p.Id != me.Id).ToList();
        var tab = Active;
        var movable = !_private && !IsApp && tab is { IsStartPage: false } && tab.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase);
        var items = new List<MenuEntry>
        {
            new("me", me.Name, Icon: Initial(me), Value: me.Color, Kind: "profile-head",
                Hint: $"Its own sign-ins, history, bookmarks, passwords and downloads. {OpenIn(me, long_: true)}."),
            new("edit", "Edit name and colour", Icon: ""),
        };
        if (others.Count > 0)
        {
            items.Add(MenuEntry.Line);
            items.Add(new(null, "Your other profiles", Kind: "caption"));
            items.AddRange(others.Select(p => new MenuEntry("open:" + p.Id, p.Name, Icon: Initial(p), Value: p.Color, Hint: OpenIn(p), Kind: "profile")));
            items.Add(new("move", "Move this tab to…", Icon: "", Disabled: !movable,
                Sub: movable ? [.. others.Select(p => new MenuEntry("move:" + p.Id, p.Name, Icon: Initial(p), Value: p.Color, Kind: "profile"))] : null));
        }
        items.Add(MenuEntry.Line);
        if (!_private) items.Add(new("private", "Private window", Icon: "", Hint: "Nothing kept", Kind: "hint-end"));
        items.Add(new("add", "Add a profile", Icon: ""));
        items.Add(new("manage", "Manage profiles", Icon: ""));
        ShowShellMenu("profiles", 0, 4, items, (id, _) => OnProfileMenu(id), alignRight: true, width: 320, at: "#profile");
    }

    // ---- Adding a profile (mockup 3): what it keeps apart and what all profiles share, said before it is made ----

    private string _addName = "";
    private string? _addColor;
    private string _addStart = "empty";

    internal void ShowAddProfile()
    {
        _addName = "";
        _addColor = null;
        _addStart = "empty";
        OpenPanel("New profile", AddProfileBody);
    }

    private IEnumerable<UiNode?> AddProfileBody(Ui ui)
    {
        var all = Profiles.All();
        var color = _addColor ?? Profiles.Colors.FirstOrDefault(c => all.All(p => !string.Equals(p.Color, c, StringComparison.OrdinalIgnoreCase))) ?? Profiles.Colors[all.Count % Profiles.Colors.Length];
        var name = _addName.Trim();
        var shown = name.Length > 0 ? name : "New profile";
        var me = CurrentProfileInfo;
        void Again() => RefreshPanel("New profile");
        // The name arrives as the field loses the keyboard, often on the way to a click on Create: drawn again a moment
        // later, so that click still lands on the button it was aimed at.
        async void AgainSoon() { await Task.Delay(300); if (IsDrawerShowing("New profile")) Again(); }
        UiNode Line(int glyph, string text) => ui.Across(ui.Icon(glyph, 13, "Text3").Margin(0, 2, 8, 0), ui.Text(text, 12.5)).Margin(0, 3, 0, 3);

        void Create()
        {
            var text = _addName.Trim();
            if (text.Length == 0) return;
            var made = Profiles.Add(text, color);
            if (_addStart == "bookmarks") CopyBookmarksTo(made.Id);
            var start = _addStart;
            CloseDrawer();
            ShowProfileEverywhere();
            var win = OpenProfile(made.Id);
            win.ShowToast($"This is {made.Name}", $"Your {me.Name} windows are untouched.");
            if (start == "import") _ = win.Ready.ContinueWith(_ => win.Dispatcher.BeginInvoke(win.ShowImport), TaskScheduler.Default);
        }

        yield return ui.Scroll(
            ui.Muted("A separate browser for one part of your life, in its own windows."),
            ui.Card(ui.Stack(
                ui.Columns("auto minmax(0, 1fr)",
                    ui.Badge(name.Length > 0 ? name[..1].ToUpperInvariant() : "?", color, 40).Margin(0, 0, 12, 0),
                    ui.Input(_addName, text => { _addName = text; AgainSoon(); }, max: 30, placeholder: "Name, for example Work", label: "Profile name", enter: _ => Create()))
                    .With("align", "stretch"),
                ui.Swatches(Profiles.Colors, color, c => { _addColor = c; Again(); }).Margin(0, 12, 0, 0)).Margin(14, 12, 14, 12),
                ui.Row("On the taskbar", "Its windows get a button of their own, with this mark.", ui.Image(ProfileMark(color, shown), 32))),
            ui.Heading($"{shown} keeps its own"),
            ui.Card(ui.Stack(
                Line(0xE8FB, "Sign-ins and passwords"),
                Line(0xE8FB, "History and open tabs"),
                Line(0xE8FB, "Bookmarks and start page"),
                Line(0xE8FB, "Downloads and their folder"),
                Line(0xE8FB, "Extensions and installed apps")).Margin(14, 10, 14, 10)),
            ui.Heading("Shared by all profiles"),
            ui.Card(ui.Stack(
                Line(0xE8AB, "Look: light, dark, black"),
                Line(0xE8AB, "Keyboard shortcuts"),
                Line(0xE8AB, "Start with Windows"),
                Line(0xE8AB, "Vireo's updates")).Margin(14, 10, 14, 10)),
            ui.Heading("Start with"),
            ui.Card(ui.Choice<string>([("Nothing: start empty", "empty"), ($"A copy of {me.Name}'s bookmarks", "bookmarks"), ("Everything from another browser…", "import")],
                _addStart, v => { _addStart = v; Again(); }).Margin(6))
        ).Padding(20, 0, 20, 16);
        // The buttons stay on screen under the list (they were cut off at the bottom of a short window).
        yield return ui.Across(
            ui.Button("Cancel", CloseDrawer).Margin(0, 0, 8, 0),
            ui.Button(name.Length > 0 ? $"Create {name}" : "Create", Create, "primary")).Padding(20, 12, 20, 20).With("class", "k-foot");
    }

    /// <summary>The new profile starts with this profile's bookmarks and folders (a copy: each keeps its own from then on).</summary>
    private void CopyBookmarksTo(string profileId)
    {
        try
        {
            _library.Flush();
            var from = Path.Combine(Profile.Folder, "library");
            var to = Path.Combine(Core.ProfileContext.FolderFor(profileId), "library");
            Directory.CreateDirectory(to);
            foreach (var file in new[] { "bookmarks.json", "bookmark-folders.json" })
                if (File.Exists(Path.Combine(from, file))) File.Copy(Path.Combine(from, file), Path.Combine(to, file), overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log("Copying bookmarks to a new profile", e); }
    }

    /// <summary>The profile's taskbar mark (the bird with its dot) as a picture for the interface.</summary>
    private static string ProfileMark(string color, string name)
    {
        try
        {
            var bird = Host.Taskbar.Largest(App.IconPath);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(WebApps.Scaled(Host.Taskbar.Badged(bird, color, name), 64)));
            using var ms = new MemoryStream();
            png.Save(ms);
            return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
        }
        catch (Exception e) when (e is IOException or NotSupportedException or ArgumentException or UriFormatException) { return ""; }
    }

    /// <summary>What a profile holds, read from its own files: bookmarks, pages in its history, its installed apps.</summary>
    private static (int Bookmarks, int History, List<string> Apps) WhatIsIn(string id)
    {
        var loaded = Core.ProfileContext.Loaded.FirstOrDefault(p => p.Id == id);
        int bookmarks = 0, history = 0;
        if (loaded?.Library is { } lib) { bookmarks = lib.Bookmarks.Count; history = lib.HistoryCount; }
        else
        {
            using var read = new Library(Path.Combine(Core.ProfileContext.FolderFor(id), "library"));
            bookmarks = read.Bookmarks.Count;
            history = read.HistoryCount;
        }
        var apps = (loaded ?? Core.ProfileContext.Get(id)).Apps.All().Where(a => a.Installed).Select(a => a.Name).ToList();
        return (bookmarks, history, apps);
    }

    /// <summary>Removes a profile: its windows close, its apps leave the Start menu, and it is kept 7 days for Bring back.</summary>
    internal static void RemoveProfile(string id)
    {
        if (id.Length == 0) return;
        CloseProfile(id);
        try { Core.ProfileContext.Get(id).Apps.HideShortcuts(); } catch (Exception e) { App.Log("Hiding a removed profile's apps", e); }
        Profiles.Remove(id);
        Core.ProfileContext.Forget(id);
        SiteRulesNow.ForgetProfile(id);
        ShowProfileEverywhere();
    }

    /// <summary>A removed profile comes back with everything it had, its apps' shortcuts too.</summary>
    internal static bool BringBackProfile(string id)
    {
        if (!Profiles.BringBack(id)) return false;
        try { Core.ProfileContext.Get(id).Apps.RestoreShortcuts(); } catch (Exception e) { App.Log("Bringing back a profile's apps", e); }
        ShowProfileEverywhere();
        return true;
    }

    // ---- Links from other programs (mockup 4) ----

    private static Core.SiteRules? s_siteRules;

    /// <summary>Which sites open in which profile (Vireo's own: kept in the first profile's folder).</summary>
    internal static Core.SiteRules SiteRulesNow => s_siteRules ??= new Core.SiteRules(Core.ProfileContext.Default.Folder);

    /// <summary>
    /// Where a link from another program goes, with two or more profiles (null: one profile, or not a web link: as before).
    /// Installed apps were asked first (OpenInApp).
    /// </summary>
    internal static (Core.LinkRoute Route, string? Profile)? RouteLink(string link, bool canAsk)
    {
        var ids = Profiles.All().Select(p => p.Id).ToList();
        if (ids.Count < 2 || Core.SiteRules.SiteOfLink(link) is null) return null;
        var choice = SettingsNow.LinkProfile == "-" ? "" : SettingsNow.LinkProfile; // "-": always the first profile
        var last = ids.Contains(LastProfileId) ? LastProfileId : "";
        var (route, profile) = Core.LinkRouter.Decide(link, null, ids, SiteRulesNow, _ => null, ask: canAsk && choice == "ask", last);
        // "Always <profile>" in Settings: links without a rule go there.
        if (route == Core.LinkRoute.LastUsed && choice != "ask" && choice != "last" && ids.Contains(choice)) profile = choice;
        return (route, profile);
    }

    /// <summary>
    /// The chooser: which profile a link from another program opens in. Enter takes the one used last, 1, 2, 3 pick; it can
    /// remember the answer for the whole site. Closed without a choice, the link still opens (in the one used last).
    /// </summary>
    internal void AskProfileForLink(string link)
    {
        var all = Profiles.All();
        var last = all.FirstOrDefault(p => p.Id == LastProfileId) ?? all[0];
        var ordered = all.Where(p => p != last).Prepend(last).ToList();
        var site = Core.SiteRules.SiteOfLink(link) ?? link;
        var shown = Uri.TryCreate(link, UriKind.Absolute, out var u) ? (u.Host + u.PathAndQuery).TrimEnd('/') : link;
        var remember = false;
        var done = false;
        var items = new List<MenuEntry>
        {
            new(null, "A link from another program", Kind: "caption"),
            new(null, shown.Length > 60 ? shown[..57] + "…" : shown, Kind: "caption-strong"),
        };
        items.AddRange(ordered.Select((p, i) => new MenuEntry("open:" + p.Id, p.Name, Icon: Initial(p), Value: p.Color, Kind: "profile",
            Hint: i == 0 ? "Used last" : null, Key: i == 0 ? "Enter" : i < 9 ? (i + 1).ToString() : null)));
        items.Add(MenuEntry.Line);
        items.Add(new("always", $"Always open {site} in the profile I pick", Kind: "check-keep"));
        Activate();
        ShowShellMenu("link-profile", 0, 6, items, (id, keep) =>
        {
            if (id == "always") { remember = !remember; return; }
            if (!id.StartsWith("open:", StringComparison.Ordinal)) return;
            done = true;
            var profile = id[5..];
            if (remember) SiteRulesNow.Set(link, profile);
            OpenBrowserFromOutside(link, profile);
        }, width: 380, at: "#omnibox", select: 0, closed: () =>
        {
            if (done) return;
            done = true;
            OpenBrowserFromOutside(link, last.Id);
        });
    }

    private static string Initial(Profile p) => p.Name.Trim().Length > 0 ? p.Name.Trim()[..1].ToUpperInvariant() : "?";

    private void OnProfileMenu(string id)
    {
        switch (id)
        {
            case "edit": case "manage": ShowProfiles(); return;
            case "add": ShowAddProfile(); return;
            case "private": OpenPrivateWindow(); return;
        }
        if (id.StartsWith("open:", StringComparison.Ordinal)) OpenProfile(id[5..]);
        else if (id.StartsWith("move:", StringComparison.Ordinal)) _ = MoveTabToProfileAsync(id[5..]);
    }

    /// <summary>
    /// The tab goes to another profile: its page opens there (signed in as that profile is), and the tab here closes. Said
    /// plainly, since the site may show a different account.
    /// </summary>
    internal async Task<MainWindow?> MoveTabToProfileAsync(string profileId, BrowserTab? tab = null)
    {
        tab ??= Active;
        if (tab is null || _private || IsApp || profileId == Profile.Id || Profiles.All().All(p => p.Id != profileId)) return null;
        var url = tab.Url;
        var to = OpenProfile(profileId, url);
        var from = CurrentProfileInfo.Name;
        if (_tabs.Count > 1) await CloseTabAsync(tab);
        else GoHome();
        var name = Profiles.Find(profileId).Name;
        to.ShowToast($"Moved here from {from}", $"You are signed in as {name} on this site.");
        return to;
    }
    internal void ShowProfiles()
    {
        _confirmRemoveProfile = null;
        _newProfileName = "";
        _newProfileColor = null;
        OpenPanel("Profiles", ProfilesPanelBody);
    }

    private string? _confirmRemoveProfile;
    private string _newProfileName = "";
    private string? _newProfileColor;

    /// <summary>
    /// Profiles: this one (rename, colour, a desktop shortcut), the others (open, shortcut, remove with a second click to
    /// confirm), and a new one. The old panel's measures: a page 20 px in with 24 below, cards of rows, 40 and 30 px badges.
    /// </summary>
    private IEnumerable<UiNode?> ProfilesPanelBody(Ui ui)
    {
        var all = Profiles.All();
        var me = all.First(p => p.Id == Profile.Id);
        void Again() { ShowProfileEverywhere(); RefreshPanel("Profiles"); }
        UiNode Shortcut(Profile p, bool icon)
        {
            void Make()
            {
                var made = Profiles.CreateShortcut(p);
                ShowToast(made is null ? "Shortcut" : "Shortcut on the desktop", made is null ? "Windows would not make one here." : $"Vireo - {p.Name}", null, isError: made is null);
            }
            return icon ? ui.IconButton(0xE8A7, Make, "Desktop shortcut", glyphSize: 13) : ui.Button("Create", Make);
        }
        string Letter(Profile p) => p.Name.Length > 0 ? p.Name[..1] : "?";

        var page = new List<UiNode?>
        {
            ui.Muted("Each profile is a separate browser: its own sign-ins and cookies, history, bookmarks, settings and extensions. Nothing is shared between them, so work and personal never mix."),
            ui.Heading("This window"),
            ui.Card(
                ui.Stack(
                    ui.Columns("auto minmax(0, 1fr)",
                        ui.Badge(Letter(me), me.Color, 40).Margin(0, 0, 12, 0),
                        ui.Input(me.Name, text =>
                        {
                            if (text.Trim().Length == 0 || text.Trim() == me.Name) return;
                            Profiles.Update(me with { Name = text });
                            Again();
                        }, max: 30, label: "Profile name")).With("align", "stretch").Margin(14, 12, 14, 6),
                    ui.Swatches(Profiles.Colors, me.Color, c => { Profiles.Update(me with { Color = c }); Again(); }).Margin(14, 2, 14, 12)),
                ui.Row("Desktop shortcut", "Opens this profile directly.", Shortcut(me, icon: false))),
        };

        var others = all.Where(p => p.Id != Profile.Id).ToList();
        if (others.Count > 0)
        {
            page.Add(ui.Heading("Other profiles"));
            page.Add(ui.Card([.. others.Select(p => ui.Columns("auto minmax(0, 1fr) auto",
                ui.Badge(Letter(p), p.Color, 30).Margin(0, 0, 12, 0),
                ui.Stack(ui.Text(p.Name, 13.5, 500, trim: true), ui.Muted(OpenIn(p))).With("self", "center"),
                ui.Across(
                    ui.Button("Open", () => OpenProfile(p.Id)).Margin(0, 0, 4, 0),
                    Shortcut(p, icon: true),
                    p.Id.Length > 0 ? ui.Button("Remove…", () => { _confirmRemoveProfile = p.Id; RefreshPanel("Profiles"); }, "ghost") : null)).Margin(14, 10, 10, 10))]));
        }

        // Removing (mockup 7): what goes is counted from the profile itself, and it can be brought back for 7 days.
        if (_confirmRemoveProfile is { } removing && others.FirstOrDefault(p => p.Id == removing) is { } gone)
        {
            var (bookmarks, history, apps) = WhatIsIn(gone.Id);
            var rest = string.Join(" and ", all.Where(p => p.Id != gone.Id).Select(p => p.Name));
            page.Add(ui.Heading($"Remove {gone.Name}?"));
            page.Add(ui.Card(ui.Stack(
                ui.Text($"Its windows close and it disappears from Vireo. {rest} {(all.Count > 2 ? "are" : "is")} not touched.", 12.5, color: "Text2").Margin(0, 0, 0, 8),
                ui.Columns("minmax(0, 1fr) auto", ui.Text("Sign-ins and saved passwords", 12.5), ui.Muted("Go with it")),
                ui.Columns("minmax(0, 1fr) auto", ui.Text("Bookmarks", 12.5), ui.Number($"{bookmarks:N0}")),
                ui.Columns("minmax(0, 1fr) auto", ui.Text("History", 12.5), ui.Number(history == 1 ? "1 page" : $"{history:N0} pages")),
                ui.Columns("minmax(0, 1fr) auto", ui.Text("Installed apps", 12.5), ui.Muted(apps.Count == 0 ? "None" : string.Join(", ", apps))),
                ui.Columns("minmax(0, 1fr) auto", ui.Text("Downloaded files", 12.5), ui.Muted("Stay in your folder")),
                ui.Across(ui.Icon(0xE7A7, 13, "Text3").Margin(0, 2, 8, 0),
                    ui.Text($"Kept for 7 days: Profiles shows \"{gone.Name}, removed\" with Bring back until then. After that it is deleted for good.", 12, color: "Text3")).Margin(0, 10, 0, 0),
                ui.Across(
                    ui.Button("Cancel", () => { _confirmRemoveProfile = null; RefreshPanel("Profiles"); }).Margin(0, 0, 8, 0),
                    ui.Button($"Remove {gone.Name}", () =>
                    {
                        _confirmRemoveProfile = null;
                        RemoveProfile(gone.Id);
                        Again();
                    }, "danger")).Margin(0, 14, 0, 0)).Margin(14, 12, 14, 14)));
        }

        var removed = Profiles.RemovedList();
        if (removed.Count > 0)
        {
            page.Add(ui.Heading("Removed"));
            page.Add(ui.Card([.. removed.Select(r => ui.Columns("auto minmax(0, 1fr) auto",
                ui.Badge(Letter(r.Profile), "#A1A1AA", 30).Margin(0, 0, 12, 0),
                ui.Stack(ui.Text($"{r.Profile.Name}, removed", 13.5, 500, trim: true),
                    ui.Muted($"Deleted for good on {r.Until.ToLocalTime():d MMMM}")).With("self", "center"),
                ui.Button("Bring back", () => { BringBackProfile(r.Profile.Id); Again(); })).Margin(14, 10, 10, 10))]));
        }

        page.Add(ui.Heading("Add a profile"));
        var color = _newProfileColor ?? Profiles.Colors[all.Count % Profiles.Colors.Length];
        void Add()
        {
            var text = _newProfileName.Trim();
            if (text.Length == 0) return;
            var p = Profiles.Add(text, color);
            _newProfileName = "";
            _newProfileColor = null;
            OpenProfile(p.Id);
            Again();
        }
        page.Add(ui.Card(ui.Stack(
            ui.Text("Name", 12, color: "Text2").Margin(0, 0, 0, 6),
            ui.Input(_newProfileName, text => { _newProfileName = text; }, max: 30, label: "New profile's name", enter: _ => Add()),
            ui.Swatches(Profiles.Colors, color, c => _newProfileColor = c).Margin(0, 12, 0, 0),
            ui.Button("Add and open", Add, "primary").With("self", "flex-start").Margin(0, 12, 0, 0)).Margin(14, 12, 14, 14)));

        yield return ui.Scroll([.. page]).Padding(20, 0, 20, 24);
    }
}
