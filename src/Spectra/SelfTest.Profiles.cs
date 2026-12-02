using System.Diagnostics;
using System.IO;
using Spectra.Services;

namespace Spectra;

internal sealed partial class SelfTest
{
    /// <summary>A second profile runs as its own Spectra with its own data (profiles are local: nothing is synced).</summary>
    private async Task RunProfileStepsAsync()
    {
        // ---- Profiles: a second one runs as its own Spectra with its own data ----
        var root = Path.Combine(Path.GetTempPath(), "spectra-selftest-profiles-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("SPECTRA_PROFILES_ROOT", root);
        Process? other = null;
        try
        {
            var work = Profiles.Add("Work", Profiles.Colors[1]);
            w.ShowProfiles();
            await Task.Delay(800);
            await Shot("45-profiles");
            var before = Process.GetProcessesByName("Spectra").Select(p => p.Id).ToHashSet();
            Profiles.Launch(work.Id);
            for (var i = 0; i < 60 && other is null; i++)
            {
                await Task.Delay(500);
                other = Process.GetProcessesByName("Spectra").FirstOrDefault(p => !before.Contains(p.Id));
            }
            string title = "";
            for (var i = 0; i < 40 && other is not null && !title.Contains("Work"); i++) { await Task.Delay(500); other.Refresh(); title = other.MainWindowTitle; }
            Check("a second profile opens in its own Spectra", other is not null && title.Contains("Work"), title);
            Check("with a data folder of its own", Directory.Exists(Profiles.FolderOf(work.Id)) && Profiles.FolderOf(work.Id) != w.DataFolder, Profiles.FolderOf(work.Id));
            w.CloseDrawer();
        }
        finally
        {
            try { if (other is { HasExited: false }) { other.Kill(entireProcessTree: true); other.WaitForExit(5000); } } catch { }
            Environment.SetEnvironmentVariable("SPECTRA_PROFILES_ROOT", null);
            await Task.Delay(1500);
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
