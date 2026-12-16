using System.Diagnostics;
using System.IO;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// A second profile opens in this same Vireo, as a window of its own with its own data: its own folder, cookies and
    /// settings, while the settings that belong to Vireo as a whole follow from one profile to the other. Its page engine
    /// goes when its last window closes. (Profiles are local: nothing is synced.)
    /// </summary>
    private async Task RunProfileStepsAsync()
    {
        var before = Environment.GetEnvironmentVariable("VIREO_PROFILES_ROOT");
        var root = Path.Combine(Path.GetTempPath(), "vireo-selftest-profiles-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("VIREO_PROFILES_ROOT", root);
        MainWindow? win = null;
        Profile? work = null;
        try
        {
            work = Profiles.Add("Work", Profiles.Colors[1]);
            MainWindow.ShowProfileEverywhere();
            // Two profiles: each window wears its profile's colour and name (with one, nothing showed).
            var first = Profiles.Find("");
            Check("with two profiles the window shows its profile's name and colour", w.ProfileShown == (first.Name, first.Color), $"{w.ProfileShown}");
            for (var i = 0; i < 30 && (await w.ProfileBandDrawnAsync() ?? "") is "" or "transparent"; i++) await Task.Delay(100);
            Check("the window's bar is drawn in its profile's colour", string.Equals(await w.ProfileBandDrawnAsync(), first.Color, StringComparison.OrdinalIgnoreCase), await w.ProfileBandDrawnAsync());
            await Shot("45a-profile-band");

            // The profile button's menu: whose browser this is, the others, moving the tab, adding.
            w.ShowProfileMenu();
            await Task.Delay(600);
            var menu = await w.ShellQueryAsync<string>("(() => { const m = document.querySelector('.menu'); return m ? [...m.querySelectorAll('.profile-head .title, .item.profile .label span:first-child')].map(e => e.textContent).join(',') : 'no menu'; })()");
            Check("the profile menu says whose browser this is and lists the other profiles", menu == $"{first.Name},Work", menu);
            await Shot("45b-profile-menu");
            w.HideMenu();

            // Profiles (mockup 1-3): each profile is a card with Edit, not a form; Edit opens "Edit <name>", nothing changes
            // until Save; adding is the same editor, empty, at the end of the list.
            const string panelText = "document.querySelector('.sp-card')?.innerText || ''";
            const string panelInputs = "document.querySelectorAll('.sp-card input').length";
            w.ShowProfiles();
            await Task.Delay(800);
            var cards = await w.ShellQueryAsync<string>(panelText);
            Check("Profiles shows each profile as a card with Edit, and no form until Edit is pressed",
                cards.Contains("This window") && cards.Contains("Work") && cards.Contains("Add a profile") && cards.Contains("Edit")
                && await w.ShellQueryAsync<int>(panelInputs) == 0, cards.Replace('\n', '|'));
            await Shot("45-profiles");
            w.EditProfileForTest("");
            await Task.Delay(600);
            var editing = await w.ShellQueryAsync<string>(panelText);
            Check("Edit opens the card into an editor that says what it edits", editing.Contains($"Edit {first.Name}") && editing.Contains("Save")
                && editing.Contains("Desktop shortcut") && await w.ShellQueryAsync<int>(panelInputs) == 1, editing.Replace('\n', '|'));
            await Shot("45f-profile-edit");
            w.TypeProfileNameForTest("Not kept");
            w.EditProfileForTest(null); // Cancel
            await Task.Delay(300);
            Check("Cancel leaves the profile as it was", Profiles.Find("").Name == first.Name, Profiles.Find("").Name);
            w.EditProfileForTest(work.Id);
            w.TypeProfileNameForTest("Work 2");
            w.SaveProfileForTest();
            await Task.Delay(300);
            Check("Save keeps the new name, and the card comes back", Profiles.Find(work.Id).Name == "Work 2" && w.ProfileEditing is null, $"{Profiles.Find(work.Id).Name} {w.ProfileEditing}");
            Profiles.Update(Profiles.Find(work.Id) with { Name = "Work" });
            w.CloseDrawer();
            await Task.Delay(400);
            w.ShowAddProfile();
            await Task.Delay(800);
            var adding = await w.ShellQueryAsync<string>(panelText);
            var nameHint = await w.ShellQueryAsync<string>("document.querySelector('.sp-card input')?.placeholder || ''");
            Check("Add a profile opens the same editor, empty, at the end of the list", w.ProfileEditing == "new" && adding.Contains("New profile")
                && adding.Contains("Add and open") && nameHint == "For example, Shopping", $"{w.ProfileEditing} '{nameHint}'");
            await Shot("45c-profile-add");
            w.CloseDrawer();

            // A link from another program, no site rule: the chooser asks (Enter takes the one used last).
            w.AskProfileForLink($"{baseUrl}/plain.html?from=chooser");
            await Task.Delay(600);
            var chooser = await w.ShellQueryAsync<string>("(() => { const m = document.querySelector('.menu'); return m ? [...m.querySelectorAll('.item.profile')].map(e => e.querySelector('.key')?.textContent || '').join(',') : 'no menu'; })()");
            Check("a link from another program asks which profile, the one used last on Enter", chooser == "Enter,2", chooser);
            await Shot("45d-link-chooser");
            w.HideMenu(); // closed without a choice: it still opens, in the one used last
            var opened = await WaitFor(() => w.AllTabs.Any(t => t.Url.Contains("from=chooser")), 6000);
            Check("closed without a choice, the link still opens (in the profile used last)", opened);
            foreach (var t in w.AllTabs.Where(t => t.Url.Contains("from=chooser")).ToList()) await w.CloseTabAsync(t, remember: false);

            // A site kept in Work: its links go there without asking.
            MainWindow.SiteRulesNow.Set($"{baseUrl}/", work.Id);
            var routed = MainWindow.RouteLink($"{baseUrl}/plain.html", canAsk: true);
            Check("a site kept in a profile opens there without asking", routed is (Core.LinkRoute.Rule, var rp) && rp == work.Id, $"{routed}");
            MainWindow.SiteRulesNow.Set($"{baseUrl}/", null);

            await RunAppsProfileBarAsync(work);

            // Settings says whose settings these are, and has where links from other programs open.
            await w.ShowSettingsAsync();
            await WaitFor(() => w.SettingsShowing, 6000);
            await Task.Delay(600);
            var page = w.Active!;
            var text = await w.EvalAsync(page, "document.body.innerText");
            Check("Settings says whose settings these are and has Links from other programs",
                text.Contains($"{first.Name}'s settings") && text.Contains("Links from other programs"), text.Length > 120 ? text[..120] : text);
            await Shot("45h-settings-profiles");
            await w.CloseSettingsAsync();

            var processes = Process.GetProcessesByName("Vireo").Length;
            win = MainWindow.OpenProfile(work.Id);
            await win.Ready;
            Check("a second profile opens as a window of this Vireo", win.Profile.Id == work.Id && win != w, win.Profile.Id);
            Check("no second Vireo starts for it", Process.GetProcessesByName("Vireo").Length == processes, $"{processes} -> {Process.GetProcessesByName("Vireo").Length}");
            Check("with a data folder of its own", win.DataFolder == Profiles.FolderOf(work.Id) && win.DataFolder != w.DataFolder, win.DataFolder);
            Check("its window says whose it is", win.Title.Contains("Work"), win.Title);
            Check("in Work's own colour and name", win.ProfileShown == ("Work", Profiles.Colors[1]), $"{win.ProfileShown}");

            // Cookies stay with their profile: one set in the first profile is not seen by the same site in Work.
            var mine = await w.OpenTabAsync($"{baseUrl}/plain.html");
            await WaitFor(() => !mine.IsLoading, 10000);
            await w.EvalAsync(mine, "document.cookie = 'who=first; path=/; max-age=600'");
            var theirs = await win.OpenTabAsync($"{baseUrl}/plain.html");
            await WaitFor(() => !theirs.IsLoading, 10000);
            var seen = await win.EvalAsync(theirs, "document.cookie");
            var own = await w.EvalAsync(mine, "document.cookie");
            Check("a cookie of one profile is not seen in another", own.Contains("who=first") && !seen.Contains("who=first"), $"first {own}, work {seen}");

            // Its own settings are its own; Vireo's (app-wide) ones follow.
            var search = w.Settings.SearchTemplate;
            win.Settings.SearchTemplate = "https://example.org/?q={0}";
            win.Settings.Commit();
            Check("a profile's own setting stays in that profile", w.Settings.SearchTemplate == search, w.Settings.SearchTemplate);
            var hint = w.Settings.PaletteHintShown;
            win.Settings.PaletteHintShown = !hint;
            win.Settings.Commit();
            Check("a setting of Vireo as a whole follows into every profile", w.Settings.PaletteHintShown == !hint);
            win.Settings.PaletteHintShown = hint;
            win.Settings.Commit();

            // The profile used last is remembered on disk: Vireo started again opens in it, and the others open at the quit
            // come back behind it.
            win.Activate();
            await WaitFor(() => MainWindow.SavedLastProfile() == work.Id, 3000);
            Check("the profile used last is remembered for the next start", MainWindow.SavedLastProfile() == work.Id, MainWindow.SavedLastProfile());
            w.Activate();
            await WaitFor(() => MainWindow.SavedLastProfile() == "", 3000);
            Check("and changes as another profile is used", MainWindow.SavedLastProfile() == "", MainWindow.SavedLastProfile());

            // Closing its last window lets its page engine go; the first profile's stays.
            var profile = win.Profile;
            win.Close();
            await WaitFor(() => profile.Env is null, 5000);
            Check("closing a profile's last window lets its page engine go", profile.Env is null && w.Profile.Env is not null);

            // A start in the first profile with Work also open at the last quit: Work comes back, behind, with no second
            // window of the first profile.
            var list = Path.Combine(Path.GetTempPath(), $"vireo-open-profiles-{Guid.NewGuid():N}.txt");
            File.WriteAllLines(list, [MainWindow.OpenProfilesMark, "-", work.Id]);
            var count = MainWindow.NormalWindows.Count;
            MainWindow.ReopenOtherProfiles("", list);
            var back = MainWindow.NormalWindows.FirstOrDefault(x => x.Profile.Id == work.Id);
            Check("a start brings back the other profiles open at the last quit, behind, and only those",
                back is not null && MainWindow.NormalWindows.Count == count + 1 && !back.IsActive && MainWindow.NormalWindows.Count(x => x.Profile.Id == "") == 1,
                $"{count} -> {MainWindow.NormalWindows.Count}");
            if (back is not null) { await back.Ready; back.Close(); }
            File.Delete(list);
            await w.CloseTabAsync(mine);
        }
        finally
        {
            if (work is not null) MainWindow.CloseProfile(work.Id);
            Environment.SetEnvironmentVariable("VIREO_PROFILES_ROOT", before);
            await Task.Delay(1500);
            try { Directory.Delete(root, true); } catch { }
            MainWindow.ShowProfileEverywhere();
        }
        Check("with one profile again the window looks as it did", w.ProfileShown == (null, null), $"{w.ProfileShown}");
    }

    /// <summary>
    /// Apps with two profiles: the bar along the bottom says whose apps are shown and fits at every icon size; switching shows
    /// the other profile's apps in its colour (from the bar, or Ctrl+2), and is remembered.
    /// </summary>
    private async Task RunAppsProfileBarAsync(Profile work)
    {
        var first = Profiles.Find("");
        Controls.PrismWidget.ShowWidget();
        await WaitFor(() => Controls.PrismWidget.IsShowing && Controls.PrismWidget.PageReadyForTest, 20000);
        try
        {
            await Task.Delay(900);
            var bar = await AppsEval("(() => { const b = document.getElementById('pbar'); return b && !b.hidden ? b.querySelectorAll('.pf:not(.more)').length + ':' + document.getElementById('pName').textContent : 'no bar'; })()");
            Check("Apps shows a profile bar with both profiles, and whose apps these are", bar == $"\"2:{first.Name}\"", bar);
            foreach (var size in new[] { "s", "m", "l" })
            {
                await AppsEval($"document.querySelector('#segSize [data-v={size}]')?.click()");
                await Task.Delay(700);
                var fits = await AppsEval("(() => { const b = document.getElementById('pbar'); return b.scrollWidth <= b.clientWidth + 1 && b.getBoundingClientRect().bottom <= innerHeight + 1; })()");
                Check($"the profile bar fits the Apps window ({size} icons)", fits == "true", fits);
                await AppsShot($"45e-apps-profiles-{size}");
            }
            await AppsEval("document.querySelector('#segSize [data-v=m]')?.click()");

            // Each profile's own Google account under its name (as if Apps had read them): the first profile has one, Work not yet.
            Controls.PrismWidget.SetAccountForTest("", new System.Text.Json.Nodes.JsonObject { ["name"] = "First Person", ["email"] = "first@example.com" });
            Controls.PrismWidget.SetAccountForTest(work.Id, null);
            await Task.Delay(400);
            var firstHeader = await Controls.PrismWidget.HeaderForTest();
            Check("Apps shows the profile's own Google account under its name", firstHeader == $"{first.Name}|first@example.com", firstHeader);

            // Ctrl+2: the second profile's apps, in its colour; remembered for next time.
            await AppsEval("document.dispatchEvent(new KeyboardEvent('keydown', { key: '2', ctrlKey: true, bubbles: true }))");
            await WaitFor(() => Controls.PrismWidget.Shown.Id == work.Id, 3000);
            await Task.Delay(700);
            var shown = await AppsEval("document.getElementById('pName').textContent + ':' + document.body.style.getPropertyValue('--accent').trim().toUpperCase()");
            Check("Ctrl+2 shows Work's apps, in Work's colour", Controls.PrismWidget.Shown.Id == work.Id && shown == $"\"Work:{work.Color.ToUpperInvariant()}\"", shown);
            Check("and Apps remembers it", MainWindow.SettingsNow.AppsProfile == work.Id, MainWindow.SettingsNow.AppsProfile);
            var workHeader = await Controls.PrismWidget.HeaderForTest();
            Check("and Work, with no Google sign-in, never shows the first profile's account", workHeader == "Work|Not signed in", workHeader);
            Controls.PrismWidget.SetAccountForTest(work.Id, new System.Text.Json.Nodes.JsonObject { ["name"] = "Work Person", ["email"] = "work@example.com" });
            await Task.Delay(400);
            workHeader = await Controls.PrismWidget.HeaderForTest();
            Check("and its own account once it has one", workHeader == "Work|work@example.com", workHeader);
            await AppsShot("45f-apps-work");

            // The full list rises from the bar.
            await AppsEval("document.querySelector('#profile .who').click()");
            await Task.Delay(500);
            var rows = await AppsEval("document.querySelectorAll('#psheet:not([hidden]) .prow').length");
            Check("the profile list opens from the header, with every profile", rows == "2", rows);
            await AppsShot("45g-apps-list");
            await AppsEval("document.querySelector('#psheet .prow').click()");
            await WaitFor(() => Controls.PrismWidget.Shown.Id == "", 3000);
            Check("picking a profile in the list shows its apps", Controls.PrismWidget.Shown.Id == "");
            await Task.Delay(400);
            var backHeader = await Controls.PrismWidget.HeaderForTest();
            Check("and back in the first profile, its own account again", backHeader == $"{first.Name}|first@example.com", backHeader);
        }
        finally
        {
            Controls.PrismWidget.ShowProfile("");
            Controls.PrismWidget.SetAccountForTest("", null);
            if (work is not null) Controls.PrismWidget.SetAccountForTest(work.Id, null);
            Controls.PrismWidget.HideWidget();
            MainWindow.SettingsNow.AppsProfile = "";
            MainWindow.SettingsNow.Commit();
        }
    }
}
