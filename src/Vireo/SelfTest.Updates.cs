using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>Settings > About as an update comes, downloads and is ready; the dot and the menu say so without opening Settings.</summary>
    private async Task RunUpdateStepsAsync()
    {
        await w.ShowSettingsAsync();
        await WaitFor(() => w.SettingsShowing, 5000);
        await Task.Delay(400);
        await w.SettingsEvalAsync("scrollTo(0, document.documentElement.scrollHeight)");
        w.ShowUpdateForTest(UpdateState.Available);
        await Task.Delay(600);
        await w.SettingsEvalAsync("scrollTo(0, document.documentElement.scrollHeight)");
        await Task.Delay(300);
        await Shot("90-update-available");
        Check("a new version shows a dot on the menu, and the menu names it", w.UpdateOffered && w.UpdateMenuWords.Contains("9.9.0"), w.UpdateMenuWords);
        w.ShowUpdateForTest(UpdateState.Downloading, 62);
        await Task.Delay(400);
        await Shot("91-update-downloading");
        w.ShowUpdateForTest(UpdateState.Ready);
        await Task.Delay(400);
        await Shot("92-update-ready");
        Check("ready: the menu offers to restart into it", w.UpdateMenuWords.StartsWith("Restart to update"), w.UpdateMenuWords);
        w.ShowUpdateForTest(UpdateState.UpToDate);
        await Task.Delay(300);
        Check("up to date: no dot", !w.UpdateOffered);
        await w.CloseSettingsAsync();

        // After an update: the start page says what is new, once (this version's own notes, no network).
        // The version's own page first (an update from an older minor version), then the small card a patch gets.
        if (MainWindow.HasWhatsNewPage)
        {
            (w.Settings.WhatsNewSeen, w.Settings.WhatsNewPageSeen) = ("1.0.0", "");
            await w.OpenWhatsNewAsync();
            var news = w.Active!;
            await WaitFor(() => w.Settings.WhatsNewSeen == Updater.Label(Updater.Current), 8000);
            Check("the What's new page opens, and is then seen", w.Settings.WhatsNewSeen == Updater.Label(Updater.Current), w.Settings.WhatsNewSeen);
            for (var t = 0; t < 50 && await w.EvalAsync(news, "document.querySelectorAll('#notes li').length > 5") != "true"; t++) await Task.Delay(100);
            Check("it says which version, and has all the notes", await w.EvalAsync(news, "document.getElementById('ver').textContent") == $"\"{Updater.Label(Updater.Current)}\""
                && await w.EvalAsync(news, "document.querySelectorAll('#notes li').length > 5") == "true");
            await Task.Delay(1500);
            Check("no Reader button on Vireo's own page", !w.ReaderButtonShown);
            foreach (var part in new[] { "downloads", "playing", "start", "tabs", "extensions", "profiles", "more" })
            {
                await w.EvalAsync(news, $"document.querySelector('.sec[data-k=\"{part}\"]').scrollIntoView({{ behavior: 'instant' }})");
                await Task.Delay(2600);
                Check($"What's new: {part} shows", await w.EvalAsync(news, $"document.querySelector('.sec[data-k=\"{part}\"]').classList.contains('in')") == "true");
                await Shot($"92b-new-{part}");
            }
            await w.CloseTabAsync(news);
        }
        w.Settings.WhatsNewSeen = "0.0.1"; // (the page was seen just now: the card is what a patch gets)
        var tab = await w.OpenTabAsync(null);
        await Task.Delay(1500);
        var shown = await w.EvalAsync(tab, "!document.getElementById('whatsNew').hidden && document.querySelectorAll('#whatsNew li').length");
        await Shot("93-whats-new");
        Check("after an update the start page says what is new", shown is "3" or "2" or "1", shown);
        // All notes opens in the card: this computer's notes, without the phone's (GitHub's release page has both).
        await w.EvalAsync(tab, "document.getElementById('wnAll').click()");
        await Task.Delay(300);
        var full = await w.EvalAsync(tab, "(() => { const f = document.getElementById('wnFull'); return f.hidden ? '' : f.textContent; })()");
        await Shot("93b-whats-new-all");
        Check("All notes opens in the card, the computer's notes only", full.Length > 200 && !full.Contains(ReleaseNotes.PhoneSection),
            full.Length > 80 ? full[..80] : full);
        await w.EvalAsync(tab, "document.getElementById('wnClose').click()");
        await WaitFor(() => w.Settings.WhatsNewSeen == Updater.Label(Updater.Current), 3000);
        Check("and once closed it does not come back", w.Settings.WhatsNewSeen == Updater.Label(Updater.Current), w.Settings.WhatsNewSeen);
    }
}
