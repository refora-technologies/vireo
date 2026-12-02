using Spectra.Services;

namespace Spectra;

internal sealed partial class SelfTest
{
    /// <summary>Settings > About as an update comes, downloads and is ready; the dot and the menu say so without opening Settings.</summary>
    private async Task RunUpdateStepsAsync()
    {
        await w.ShowSettingsAsync();
        await WaitFor(() => w.SettingsShowing, 5000);
        await Task.Delay(400);
        w.SettingsScroll?.ScrollToEnd();
        w.ShowUpdateForTest(UpdateState.Available);
        await Task.Delay(600);
        w.SettingsScroll?.ScrollToEnd();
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
        w.Settings.WhatsNewSeen = "0.0.1";
        var tab = await w.OpenTabAsync(null);
        await Task.Delay(1500);
        var shown = await w.EvalAsync(tab, "!document.getElementById('whatsNew').hidden && document.querySelectorAll('#whatsNew li').length");
        await Shot("93-whats-new");
        Check("after an update the start page says what is new", shown is "3" or "2" or "1", shown);
        await w.EvalAsync(tab, "document.getElementById('wnClose').click()");
        await WaitFor(() => w.Settings.WhatsNewSeen == Updater.Label(Updater.Current), 3000);
        Check("and once closed it does not come back", w.Settings.WhatsNewSeen == Updater.Label(Updater.Current), w.Settings.WhatsNewSeen);
    }
}
