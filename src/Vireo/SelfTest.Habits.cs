using System.IO;
using System.Windows;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// "Suggested for now" learns only from real use: a site counts after about 10 seconds in front. A site left sooner, a
    /// tab loading behind, a minimized window and a private window teach nothing. Uses made-up sites (dwell-a.example and so
    /// on), which the engine maps to the test server in self-tests: Vireo never learns from local addresses.
    /// </summary>
    private async Task RunHabitStepsAsync()
    {
        var https = w.Settings.HttpsOnly;
        w.Settings.HttpsOnly = false; // the test server speaks plain http
        var opened = new List<Models.BrowserTab>();
        try
        {
            var port = new Uri(baseUrl).Port;
            string U(string host) => $"http://{host}:{port}/pages/slow.html";
            bool Knows(string host) => w.Profile.Habits.Sites.ContainsKey(host);
            MainWindow.ForgetHabits();
            w.Activate();

            var a = await w.OpenTabAsync(U("dwell-a.example"));
            opened.Add(a);
            await WaitFor(() => !a.IsLoading && a.Url.Contains("dwell-a"), 8000);
            Check("a made-up test site opens (mapped to the test server)", a.Url.Contains("dwell-a.example") && a.Title.Length > 0, $"{a.Url} '{a.Title}'");
            Check("a site opened in front waits before it counts", w.HabitWaitingFor?.Contains("dwell-a.example") == true && !Knows("dwell-a.example"), w.HabitWaitingFor ?? "nothing waiting");
            await Task.Delay(2600);
            Check("its time in front adds up", w.HabitSecondsForTest >= 1, $"{w.HabitSecondsForTest} s, window in use {w.IsActive}");

            // Gone to another site before 10 seconds: the first is never learned.
            w.Navigate(a, U("dwell-b.example"));
            await WaitFor(() => !a.IsLoading && a.Url.Contains("dwell-b"), 8000);
            Check("a site left before 10 seconds is never learned", !Knows("dwell-a.example") && w.HabitWaitingFor?.Contains("dwell-b.example") == true, w.HabitWaitingFor ?? "nothing waiting");

            // A tab loading behind does not take the wait from the one being read.
            var behind = await w.OpenTabAsync(U("dwell-c.example"), activate: false);
            opened.Add(behind);
            await WaitFor(() => !behind.IsLoading && behind.Url.Contains("dwell-c"), 8000);
            await Task.Delay(600);
            Check("a tab loading behind does not take the wait from the one in front", w.HabitWaitingFor?.Contains("dwell-b.example") == true, w.HabitWaitingFor ?? "nothing waiting");

            // Minimized, the time stops.
            var before = w.HabitSecondsForTest;
            w.WindowState = WindowState.Minimized;
            await Task.Delay(2600);
            var whileMinimized = w.HabitSecondsForTest;
            w.WindowState = WindowState.Normal;
            w.Activate();
            await Task.Delay(300);
            Check("a minimized window's site does not add time", whileMinimized == before, $"{before} s -> {whileMinimized} s");

            w.CountHabitNow();
            Check("10 seconds in front and the site is learned", Knows("dwell-b.example") && w.HabitWaitingFor is null, string.Join(", ", w.Profile.Habits.Sites.Keys));
            Check("the tab behind was not learned", !Knows("dwell-c.example"));

            // Coming back to a tab is using its site.
            await w.ActivateAsync(behind);
            Check("switching to a tab starts its wait", w.HabitWaitingFor?.Contains("dwell-c.example") == true, w.HabitWaitingFor ?? "nothing waiting");
            w.CountHabitNow();
            Check("and then it is learned", Knows("dwell-c.example"));
            Check("only the site is kept, not the page", w.Profile.Habits.Sites.Keys.All(k => !k.Contains('/')), string.Join(", ", w.Profile.Habits.Sites.Keys));

            // A private window learns nothing and suggests nothing.
            var priv = w.OpenPrivateWindowForTest();
            try
            {
                await priv.Ready;
                priv.Settings.HttpsOnly = false;
                var p = await priv.OpenTabAsync(U("dwell-p.example"));
                await WaitFor(() => !p.IsLoading && p.Url.Contains("dwell-p"), 8000);
                Check("a private window keeps no visit waiting to count", priv.HabitWaitingFor is null, priv.HabitWaitingFor ?? "");
                priv.CountHabitNow();
                Check("and learns nothing", !Knows("dwell-p.example"));
                Check("and suggests nothing", priv.HabitSuggestionCountForTest == 0, $"{priv.HabitSuggestionCountForTest}");
            }
            finally { priv.Close(); }

            w.Profile.Habits.Save();
            var file = Path.Combine(w.Profile.Folder, "habits.json");
            Check("what Vireo learned is not readable on disk", File.Exists(file) && Vault.IsLockedFile(file) && !File.ReadAllText(file).Contains("dwell-"), file.Length > 0 ? "" : "no file");
        }
        finally
        {
            w.Settings.HttpsOnly = https;
            foreach (var t in opened) if (w.AllTabs.Contains(t)) await w.CloseTabAsync(t);
            MainWindow.ForgetHabits();
        }
    }
}
