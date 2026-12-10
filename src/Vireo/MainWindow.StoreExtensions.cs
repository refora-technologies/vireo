using System.IO;
using System.Net;
using System.Net.Http;
using Vireo.Services;

namespace Vireo;

// Extensions from the Chrome Web Store and Edge Add-ons. On an extension's page the address box offers "Add to Vireo":
// Vireo fetches the file from the store itself, checks the publisher's signature and that it is the extension on the page
// (Services/Crx3.cs), says plainly what it can do and what may not work in Vireo, and adds it only when you say so. Once a
// day each one is brought up to date from its store; an update that asks for more than you agreed to waits for you.
public partial class MainWindow
{
    private bool _storeAdding;
    private static DateTime s_storeChecked = DateTime.MinValue;

    /// <summary>For the self-test: the store's file, given instead of fetched (no network).</summary>
    internal Func<ExtensionStore, string, Task<byte[]>>? StoreSource { get; set; }
    /// <summary>For the self-test: the answer to "Add it?", given instead of asked (the question's text is kept).</summary>
    internal Func<string, string, bool>? StoreAskForTest { get; set; }
    internal string LastStoreQuestion { get; private set; } = "";

    /// <summary>The extension whose store page is shown, when it can be added here (not yet installed, a normal window).</summary>
    private (ExtensionStore Store, string Id)? StoreOffer() =>
        // The page first: the engine is asked about the profile only on a store page.
        !_private && !IsApp && !_storeAdding && Active is { } tab && StoreExtensions.FromPage(tab.Url) is { } s
        && ExtensionsAvailable && !_extensionList.Any(e => e.Id == s.Id) ? s : null;

    private void OnStoreAdd()
    {
        if (StoreOffer() is { } s) _ = AddFromStoreAsync(s.Store, s.Id);
    }

    /// <summary>Fetches, checks, asks, adds. True when it was added.</summary>
    internal async Task<bool> AddFromStoreAsync(ExtensionStore store, string id)
    {
        if (CurrentProfile is not { } profile || _storeAdding) return false;
        _storeAdding = true;
        UpdateInstallOffer();
        string? folder = null;
        try
        {
            ShowToast("Getting the extension", store == ExtensionStore.Edge ? "From Edge Add-ons" : "From the Chrome Web Store");
            var crx = await DownloadFromStoreAsync(store, id);
            var (f, json, _) = await Task.Run(() => ExtensionManager.PrepareFromStore(crx, id));
            folder = f;
            var name = ExtensionManager.ReadManifest(ExtensionManager.FindRoot(f) ?? f)?.Name ?? "this extension";
            var asks = StoreExtensions.Describe(json);
            var text = (asks.Can.Count > 0 ? "It can:\n" + string.Join("\n", asks.Can.Select(c => "•  " + c)) : "It asks for nothing that touches your pages or data.")
                + (asks.MayNotWork.Count > 0 ? $"\n\nMay not work in Vireo: {string.Join(", ", asks.MayNotWork)}." : "")
                + "\n\nChecked: signed by its publisher, and the same extension as on the store's page.";
            LastStoreQuestion = text;
            var yes = StoreAskForTest?.Invoke($"Add {name}?", text) ?? Controls.AskDialog.Ask(DialogOwner, $"Add {name}?", text, "Add extension");
            if (!yes) return false;
            await Extensions.InstallFromStoreAsync(profile, f, store);
            folder = null; // the manager has it now
            _storeUpdateWaiting.Remove(id);
            await RefreshExtensionsAsync();
            ShowToast($"Added {name}", "Its button is beside the address box", ShowExtensions);
            return true;
        }
        catch (Exception e)
        {
            App.Log("adding an extension from a store", e);
            ShowToast("Could not add the extension", e is InvalidDataException or HttpRequestException ? e.Message : "Something went wrong while adding it.", isError: true);
            return false;
        }
        finally
        {
            if (folder is not null) try { Directory.Delete(folder, true); } catch { /* gone */ }
            _storeAdding = false;
            UpdateInstallOffer();
        }
    }

    private static readonly HttpClient StoreHttp = new(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(10) })
    {
        Timeout = TimeSpan.FromMinutes(10), // a ceiling only: a slow store (Edge's can be ~50 KB/s) is fine while data keeps coming
        DefaultRequestHeaders = { { "User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36" } },
    };

    /// <summary>The extension's newest file from its store, following the store's redirects only to the stores' own hosts.</summary>
    private async Task<byte[]> DownloadFromStoreAsync(ExtensionStore store, string id)
    {
        if (StoreSource is { } test) return await test(store, id);
        var url = new Uri(StoreExtensions.DownloadUrl(store, id, _env?.BrowserVersionString ?? "130.0.0.0"));
        for (var hop = 0; hop < 6; hop++)
        {
            if (!StoreExtensions.MayFetch(url))
                throw new InvalidDataException("The store sent the file from a place Vireo does not trust, so it was not fetched.");
            using var res = await StoreHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if ((int)res.StatusCode is >= 300 and < 400 && res.Headers.Location is { } next) { url = new Uri(url, next); continue; }
            if (res.StatusCode == HttpStatusCode.NoContent) throw new InvalidDataException("The store has no version of this extension for this browser.");
            if (!res.IsSuccessStatusCode) throw new HttpRequestException($"The store did not send the extension ({(int)res.StatusCode}).");
            const long most = 100L * 1024 * 1024;
            if (res.Content.Headers.ContentLength > most) throw new InvalidDataException("The extension is too large to add.");
            await using var body = await res.Content.ReadAsStreamAsync();
            using var copy = new MemoryStream();
            var buffer = new byte[81920];
            int n;
            while (true)
            {
                // Given up only when nothing arrives for 30 s.
                using var stall = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try { n = await body.ReadAsync(buffer, stall.Token); }
                catch (OperationCanceledException) { throw new HttpRequestException("The store stopped sending the extension."); }
                if (n <= 0) break;
                copy.Write(buffer, 0, n);
                if (copy.Length > most) throw new InvalidDataException("The extension is too large to add.");
            }
            return copy.ToArray();
        }
        throw new HttpRequestException("The store sent the extension round too many places.");
    }

    // ---- Keeping them up to date ----

    /// <summary>Once a day (the first window only): each extension from a store, updated from it.</summary>
    private void ScheduleStoreUpdates()
    {
        if (_private || IsApp || !IsFirstWindow) return;
        _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ => Dispatcher.BeginInvoke(async () =>
        {
            if (DateTime.UtcNow - s_storeChecked < TimeSpan.FromHours(23)) return;
            s_storeChecked = DateTime.UtcNow;
            await UpdateStoreExtensionsAsync();
        }), TaskScheduler.Default);
    }

    /// <summary>
    /// Updates every extension added from a store to its newest version, checked as when it was added. An update that asks
    /// for more than the version you agreed to is not put in: it waits, and the Extensions panel says so.
    /// </summary>
    internal async Task<int> UpdateStoreExtensionsAsync()
    {
        if (CurrentProfile is not { } profile) return 0;
        var updated = 0;
        await RefreshExtensionsAsync();
        foreach (var (id, store) in Extensions.FromStores.ToList())
        {
            if (_extensionList.FirstOrDefault(e => e.Id == id) is not { } installed) continue;
            string? folder = null;
            try
            {
                var crx = await DownloadFromStoreAsync(store, id);
                var (f, json, _) = await Task.Run(() => ExtensionManager.PrepareFromStore(crx, id));
                folder = f;
                var fresh = ExtensionManager.ReadManifest(ExtensionManager.FindRoot(f) ?? f);
                if (fresh is null || !Version.TryParse(fresh.Version, out var newer) || !Version.TryParse(installed.Manifest.Version, out var now) || newer <= now) continue;
                var before = StoreExtensions.Describe(File.ReadAllText(Path.Combine(installed.Folder, "manifest.json")));
                var after = StoreExtensions.Describe(json);
                if (after.Can.Except(before.Can).Any())
                {
                    _storeUpdateWaiting[id] = fresh.Version;
                    continue;
                }
                await Extensions.InstallFromStoreAsync(profile, f, store);
                folder = null;
                _storeUpdateWaiting.Remove(id);
                updated++;
            }
            catch (Exception e) { App.Log($"updating extension {id}", e); }
            finally { if (folder is not null) try { Directory.Delete(folder, true); } catch { /* gone */ } }
        }
        if (updated > 0) await RefreshExtensionsAsync();
        return updated;
    }

    /// <summary>Updates that ask for more than was agreed to, by id (their new version): shown in the Extensions panel.</summary>
    private readonly Dictionary<string, string> _storeUpdateWaiting = [];
}
