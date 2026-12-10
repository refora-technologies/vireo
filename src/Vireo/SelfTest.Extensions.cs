using System.IO;
using System.IO.Compression;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    private static string MakeSampleExtension()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vireo-sample-ext-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "manifest.json"), """
            {
              "manifest_version": 3, "name": "Vireo Test Extension", "version": "1.2.3", "description": "Marks every page and has a popup.",
              "action": { "default_popup": "popup.html", "default_title": "Test" },
              "content_scripts": [ { "matches": ["<all_urls>"], "js": ["content.js"], "run_at": "document_idle" } ]
            }
            """);
        File.WriteAllText(Path.Combine(dir, "content.js"), "document.documentElement.setAttribute('data-vireo-ext', 'yes');");
        File.WriteAllText(Path.Combine(dir, "popup.html"), "<!doctype html><html><body style=\"width:320px;margin:0;background:#222;color:#fff;font:15px sans-serif\"><h1 id=\"t\">Hello from the extension</h1><script src=\"popup.js\"></script></body></html>");
        File.WriteAllText(Path.Combine(dir, "popup.js"), "document.getElementById('t').textContent += ' - its script ran';");
        return dir;
    }

    /// <summary>The sample extension as a store would serve it: a CRX3 file signed with <paramref name="key"/>.</summary>
    private static byte[] StoreFile(System.Security.Cryptography.RSA key, string version, string? extraPermission = null)
    {
        var dir = MakeSampleExtension();
        try
        {
            var manifest = Path.Combine(dir, "manifest.json");
            var text = File.ReadAllText(manifest).Replace("\"1.2.3\"", $"\"{version}\"");
            if (extraPermission is not null) text = text.Replace("\"action\":", $"\"permissions\": [\"{extraPermission}\"], \"action\":");
            File.WriteAllText(manifest, text);
            var zip = Path.Combine(Path.GetTempPath(), "vireo-store-ext-" + Guid.NewGuid().ToString("N")[..6] + ".zip");
            ZipFile.CreateFromDirectory(dir, zip);
            var bytes = File.ReadAllBytes(zip);
            File.Delete(zip);
            return Services.Crx3.Pack(bytes, key);
        }
        finally { try { Directory.Delete(dir, true); } catch { /* gone */ } }
    }

    /// <summary>
    /// "Add to Vireo" on a store's page, offline: the store's file is given to Vireo as the store would send it. It is checked
    /// (signature, and that it is the extension on the page), what it can do is said before it is added, it keeps its store
    /// id, and it is kept up to date (an update asking for more waits).
    /// </summary>
    private async Task RunStoreExtensionStepsAsync(PageSite site)
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        var id = Services.Crx3.IdForKey(key.ExportSubjectPublicKeyInfo());
        var serve = StoreFile(key, "1.2.3");
        var asked = "";
        var answer = true;
        w.StoreSource = (_, _) => Task.FromResult(serve);
        w.StoreAskForTest = (title, text) => { asked = title + "\n" + text; return answer; };
        try
        {
            Check("a store's extension page is known by its address",
                Services.StoreExtensions.FromPage($"https://chromewebstore.google.com/detail/vireo-test/{id}") == (Services.ExtensionStore.Chrome, id));

            answer = false;
            var declined = await w.AddFromStoreAsync(Services.ExtensionStore.Chrome, id);
            await w.RefreshExtensionsAsync();
            Check("saying no adds nothing", !declined && w.InstalledExtensions.All(e => e.Id != id), asked);

            answer = true;
            var added = await w.AddFromStoreAsync(Services.ExtensionStore.Chrome, id);
            await w.RefreshExtensionsAsync();
            Check("an extension from a store is added after saying what it can do",
                added && asked.Contains("Read and change what you see on every site") && asked.Contains("signed by its publisher"), asked);
            var ext = w.InstalledExtensions.FirstOrDefault(e => e.Id == id);
            Check("it keeps its store id (the publisher's key is in its manifest)", ext is not null, string.Join(", ", w.InstalledExtensions.Select(e => e.Id)));
            var tab = await w.OpenTabAsync(site.Base + "/plain.html");
            await WaitFor(() => !tab.IsLoading && tab.Title == "Plain");
            for (var i = 0; i < 30 && await w.EvalAsync(tab, "document.documentElement.getAttribute('data-vireo-ext')") != "\"yes\""; i++) await Task.Delay(200);
            Check("and it runs", await w.EvalAsync(tab, "document.documentElement.getAttribute('data-vireo-ext')") == "\"yes\"");
            await w.CloseTabAsync(tab, remember: false);

            serve = StoreFile(key, "1.3.0");
            var updated = await w.UpdateStoreExtensionsAsync();
            Check("a newer version from its store is put in", updated == 1 && w.InstalledExtensions.FirstOrDefault(e => e.Id == id)?.Manifest.Version == "1.3.0",
                $"{updated} updated, now {w.InstalledExtensions.FirstOrDefault(e => e.Id == id)?.Manifest.Version}");
            serve = StoreFile(key, "1.4.0", "cookies");
            updated = await w.UpdateStoreExtensionsAsync();
            Check("an update that asks for more waits for you", updated == 0 && w.InstalledExtensions.FirstOrDefault(e => e.Id == id)?.Manifest.Version == "1.3.0",
                $"{updated} updated, now {w.InstalledExtensions.FirstOrDefault(e => e.Id == id)?.Manifest.Version}");
            w.ShowExtensions();
            await Task.Delay(900);
            await Shot("36b-extensions-store");
            w.CloseDrawer();

            await w.Extensions.RemoveAsync(w.CurrentProfile!, id);
            var good = StoreFile(key, "1.2.3");
            serve = (byte[])good.Clone();
            serve[^40] ^= 0xFF; // changed after it was signed
            var changed = await w.AddFromStoreAsync(Services.ExtensionStore.Chrome, id);
            serve = good;
            using var other = System.Security.Cryptography.RSA.Create(2048);
            var wrongId = await w.AddFromStoreAsync(Services.ExtensionStore.Chrome, Services.Crx3.IdForKey(other.ExportSubjectPublicKeyInfo()));
            await w.RefreshExtensionsAsync();
            Check("a file changed after signing is refused", !changed);
            Check("a file that is another extension than the page's is refused", !wrongId && w.InstalledExtensions.All(e => e.Id != id));
        }
        finally
        {
            w.StoreSource = null;
            w.StoreAskForTest = null;
            foreach (var e in w.InstalledExtensions.ToList()) await w.Extensions.RemoveAsync(w.CurrentProfile!, e.Id);
            await w.RefreshExtensionsAsync();
        }
    }

    /// <summary>Installing, running, showing and removing a real extension.</summary>
    private async Task RunExtensionStepsAsync()
    {
        if (!w.ExtensionsAvailable) { Console.WriteLine("SKIP  extension steps (no profile yet)"); return; }
        using var site = new PageSite().Html("/plain.html", "<!doctype html><title>Plain</title><body><p>hello</p></body>");
        var dir = MakeSampleExtension();
        try
        {
            var error = await w.InstallExtensionAsync(() => w.Extensions.InstallFolderAsync(w.CurrentProfile!, dir));
            await w.RefreshExtensionsAsync();
            var ext = w.InstalledExtensions.FirstOrDefault(e => e.Manifest.Name == "Vireo Test Extension");
            Check("an unpacked extension installs", error.Length == 0 && ext is not null, error);
            if (ext is null) return;
            Check("with its name, version and popup read from the manifest", ext.Manifest is { Version: "1.2.3", PopupPath: "popup.html" } && ext.PopupUrl == $"chrome-extension://{ext.Id}/popup.html", ext.PopupUrl);

            var tab = await w.OpenTabAsync(site.Base + "/plain.html");
            await WaitFor(() => !tab.IsLoading && tab.Title == "Plain");
            for (var i = 0; i < 30 && await w.EvalAsync(tab, "document.documentElement.getAttribute('data-vireo-ext')") != "\"yes\""; i++) await Task.Delay(200);
            Check("its content script runs in pages", await w.EvalAsync(tab, "document.documentElement.getAttribute('data-vireo-ext')") == "\"yes\"", await w.EvalAsync(tab, "String(document.documentElement.getAttribute('data-vireo-ext'))"));

            Check("it gets a button next to the address bar", w.ExtensionStripCount == 1, w.ExtensionStripCount.ToString());
            await w.OpenExtensionAsync(w.ExtensionStripFirst!);
            string text = "";
            for (var i = 0; i < 40 && !text.Contains("its script ran"); i++)
            {
                await Task.Delay(250);
                if (w.ExtensionPopupView?.CoreWebView2 is { } c) try { text = await c.ExecuteScriptAsync("document.getElementById('t') ? document.getElementById('t').textContent : ''"); } catch { /* still loading */ }
            }
            Check("pressing it opens its popup, and the popup's own script runs", text.Contains("Hello from the extension - its script ran"), text);
            await Task.Delay(400);
            await Shot("35-extension-popup");
            w.CloseExtensionPopup();

            await w.Extensions.SetEnabledAsync(w.CurrentProfile!, ext.Id, false);
            await w.RefreshExtensionsAsync();
            Check("switching it off takes the button away", w.ExtensionStripCount == 0);
            await w.Extensions.SetEnabledAsync(w.CurrentProfile!, ext.Id, true);
            await w.RefreshExtensionsAsync();
            Check("and on brings it back", w.ExtensionStripCount == 1);

            w.ShowExtensions();
            await Task.Delay(900);
            await Shot("36-extensions-panel");
            await HoverEveryButtonAsync("Extensions panel");
            w.CloseDrawer();

            await w.Extensions.RemoveAsync(w.CurrentProfile!, ext.Id);
            await w.RefreshExtensionsAsync();
            Check("removing it takes it away, with its files", w.InstalledExtensions.Count == 0 && !Directory.Exists(ext.Folder), $"{w.InstalledExtensions.Count} left");

            // the same thing as a .zip file
            var zip = Path.Combine(Path.GetTempPath(), "vireo-sample-ext-" + Guid.NewGuid().ToString("N")[..6] + ".zip");
            ZipFile.CreateFromDirectory(dir, zip);
            error = await w.InstallExtensionAsync(() => w.Extensions.InstallFileAsync(w.CurrentProfile!, zip));
            await w.RefreshExtensionsAsync();
            Check("an extension in a .zip file installs too", error.Length == 0 && w.InstalledExtensions.Count == 1, error);
            foreach (var e in w.InstalledExtensions.ToList()) await w.Extensions.RemoveAsync(w.CurrentProfile!, e.Id);
            File.Delete(zip);
            await w.RefreshExtensionsAsync();

            var bad = await w.InstallExtensionAsync(() => w.Extensions.InstallFolderAsync(w.CurrentProfile!, Path.GetTempPath() + "no-such-folder-" + Guid.NewGuid().ToString("N")));
            Check("a folder that is not an extension is refused with a reason", bad.Length > 0, bad);

            await RunStoreExtensionStepsAsync(site);
        }
        finally { try { Directory.Delete(dir, true); } catch { /* in use */ } }
    }
}
