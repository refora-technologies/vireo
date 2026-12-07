namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// "Install as an app": offered in the address bar on a site built to work as an app (its manifest asks for its own
    /// window), not on an ordinary page; and the menu's item says it goes to Apps. (Installing itself writes Start menu
    /// shortcuts, so it is not pressed here.)
    /// </summary>
    private async Task RunInstallOfferStepsAsync()
    {
        using var site = new PageSite()
            .Html("/app/", "<!doctype html><title>Notes</title><link rel=\"manifest\" href=\"/app/manifest.json\"><body><h1>Notes</h1></body>")
            .Add("/app/manifest.json", "application/manifest+json", System.Text.Encoding.UTF8.GetBytes("""{ "name": "Notes", "short_name": "Notes", "start_url": "/app/", "display": "standalone" }"""))
            .Html("/plain.html", "<!doctype html><title>Plain</title><body>just a page</body>");
        var app = await w.OpenTabAsync(site.Base + "/app/");
        await WaitFor(() => !app.IsLoading && app.Title == "Notes");
        await WaitFor(() => w.InstallOfferShowing, 5000);
        Check("a site built as an app gets the install offer in the address bar", w.InstallOfferShowing);
        await Task.Delay(500);
        await Shot("98-install-offer");
        w.ShowMenu();
        await Task.Delay(600);
        await Shot("98b-install-menu");
        // Its card sits inside its own row, clear of the row above (the address bar pill's 26 px height once squeezed it).
        var card = await w.ShellQueryAsync<string>("""
            (() => { const row = document.querySelector('.menu .item.install'); if (!row) return 'no row';
              const r = row.getBoundingClientRect(), c = row.querySelector('.well').getBoundingClientRect(), above = row.previousElementSibling.getBoundingClientRect();
              return (c.top >= r.top - 0.5 && c.bottom <= r.bottom + 0.5 && r.top >= above.bottom - 0.5 ? 'inside' : 'spills') + ' row ' + Math.round(r.height) + ' card ' + Math.round(c.height); })()
            """) ?? "no answer";
        Check("the menu's install card sits inside its row", card.StartsWith("inside"), card);
        // A row is lit only while the pointer is on it: moving from the row above onto the install card leaves one lit.
        var lit = await w.ShellQueryAsync<string>("""
            (() => { const install = document.querySelector('.menu .item.install'), above = install.previousElementSibling;
              const go = (e, type) => e.dispatchEvent(new PointerEvent(type, { bubbles: false }));
              go(above, 'pointerenter'); const before = above.classList.contains('sel');
              go(above, 'pointerleave'); go(install, 'pointerenter');
              const now = [...document.querySelectorAll('.menu .item.sel')];
              go(install, 'pointerleave');
              const after = document.querySelectorAll('.menu .item.sel').length;
              return (before && now.length === 1 && now[0] === install && after === 0 ? 'one' : 'stuck') + ' lit ' + now.length + ', after leaving ' + after; })()
            """) ?? "no answer";
        Check("a menu row is lit only while the pointer is on it", lit.StartsWith("one"), lit);
        w.HideMenu();

        w.NavigateActive(site.Base + "/plain.html");
        await WaitFor(() => !app.IsLoading && app.Title == "Plain");
        await Task.Delay(1500);
        Check("an ordinary page does not", !w.InstallOfferShowing);
        await w.CloseTabAsync(app, remember: false);

        // A site Apps already lists (YouTube here): no offer, whatever its manifest says.
        Check("a site Apps already lists is not offered", Controls.PrismWidget.CatalogAppForHost("www.youtube.com") is not null);
    }
}
