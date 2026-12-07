using System.Text.Json;

namespace Vireo;

internal sealed partial class SelfTest
{
    // The things a wheel meets on top of a page: a drop-down list, a notice built as a web component (its list inside its own
    // shadow root, as many cookie notices are), a dialog that locks the page behind it, and frames (one from the same site, one
    // from another) with their own lists.
    private const string PopupScrollPage = """
        <!doctype html><title>Popups</title>
        <style>
          body { margin: 0; font: 14px sans-serif; } .tall { height: 6000px; }
          #drop { position: absolute; left: 20px; top: 20px; width: 220px; height: 160px; overflow: auto; background: #eee; } #drop .in { height: 1500px; }
          vireo-notice { position: fixed; left: 260px; top: 20px; width: 220px; height: 160px; display: block; }
          iframe { position: fixed; top: 20px; width: 300px; height: 200px; border: 0; }
          #f1 { left: 500px; } #f2 { left: 820px; }
          #modal { position: fixed; inset: 0; background: rgba(0,0,0,.3); display: none; }
          #modal .list { position: fixed; left: 300px; top: 300px; width: 300px; height: 200px; overflow: auto; background: #fff; } #modal .list .in { height: 2000px; }
        </style>
        <div class="tall"></div>
        <div id="drop"><div class="in"></div></div>
        <vireo-notice></vireo-notice>
        <iframe id="f1"></iframe><iframe id="f2"></iframe>
        <div id="modal"><div class="list"><div class="in"></div></div></div>
        <script>
          customElements.define('vireo-notice', class extends HTMLElement {
            constructor() { super(); this.attachShadow({ mode: 'open' }).innerHTML = '<style>.box { width: 220px; height: 160px; overflow: auto; background: #ddd; } .in { height: 1500px; }</style><div class="box"><div class="in"></div></div>'; }
          });
          window.__fy = 0;
          addEventListener('message', e => { if (e.data && typeof e.data.fy === 'number') window.__fy = e.data.fy; });
          window.openModal = () => { document.body.style.overflow = 'hidden'; document.getElementById('modal').style.display = 'block'; };
          window.closeModal = () => { document.body.style.overflow = ''; document.getElementById('modal').style.display = 'none'; };
        </script>
        """;

    private const string PopupFramePage = """
        <!doctype html><title>Frame</title><body style="margin:0;height:3000px;background:linear-gradient(#cdf,#fdc)">
        <script>
          addEventListener('scroll', () => parent.postMessage({ fy: scrollY }, '*'));
          addEventListener('message', e => { if (e.data === 'top') scrollTo(0, 0); if (e.data === 'end') scrollTo(0, 99999); if (e.data === 'flood') for (let i = 0; i < 200; i++) parent.postMessage({ __vireoWheel: 1, dx: 0, dy: 1000 }, '*'); parent.postMessage({ fy: scrollY }, '*'); });
        </script></body>
        """;

    /// <summary>
    /// Smooth scrolling over the things that sit on top of a page: each glides its own list, the page behind a dialog that
    /// locks it stays still, and a frame passes the wheel on to the page at its end, gliding too.
    /// </summary>
    private async Task RunPopupScrollStepsAsync()
    {
        using var site = new PageSite();
        site.Html("/popups.html", PopupScrollPage);
        site.Html("/frame.html", PopupFramePage);
        var other = site.Base.Replace("127.0.0.1", "localhost");
        var tab = await w.OpenTabAsync(site.Base + "/popups.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Popups");
        var core = tab.View!.CoreWebView2;
        var before = w.Settings.SmoothScroll;
        w.Settings.SmoothScroll = "zen";
        MainWindow.ApplySmoothScrollEverywhere();
        await w.EvalAsync(tab, $"document.getElementById('f1').src = '{site.Base}/frame.html'; document.getElementById('f2').src = '{other}/frame.html'");
        await Task.Delay(1500);

        const string Shadow = "document.querySelector('vireo-notice').shadowRoot.querySelector('.box')";
        const string Frame1 = "document.getElementById('f1').contentWindow";

        // One turn over a point: the steps the watched value took, where it ended, and where the page ended.
        async Task<(double End, int Steps, double Page)> Turn(string watch, int x, int y, string setup = "", int notches = 1, int gapMs = 40)
        {
            await w.EvalAsync(tab, "closeModal(); document.scrollingElement.scrollTop = 0; document.getElementById('drop').scrollTop = 0; " + Shadow + ".scrollTop = 0; "
                + "document.querySelector('#modal .list').scrollTop = 0; " + Frame1 + ".scrollTo(0, 0); document.getElementById('f2').contentWindow.postMessage('top', '*'); window.__fy = 0;");
            await Task.Delay(250);
            if (setup.Length > 0) await w.EvalAsync(tab, setup);
            await Task.Delay(250);
            await w.EvalAsync(tab, $"(() => {{ const t0 = performance.now(); window.__s = []; const f = () => {{ __s.push({watch}); if (performance.now() - t0 < 1400) requestAnimationFrame(f); }}; requestAnimationFrame(f); }})()");
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = "mouseMoved", x, y })); // the pointer is there first, as with a real mouse
            await Task.Delay(50);
            for (var i = 0; i < notches; i++)
            {
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = "mouseWheel", x, y, deltaX = 0, deltaY = 100 }));
                await Task.Delay(gapMs);
            }
            await Task.Delay(1600);
            var json = JsonSerializer.Deserialize<string>(await w.EvalAsync(tab, "JSON.stringify({ s: __s, page: document.scrollingElement.scrollTop })"))!;
            using var doc = JsonDocument.Parse(json);
            var s = doc.RootElement.GetProperty("s").EnumerateArray().Select(v => Math.Round(v.GetDouble(), 1)).ToList();
            return (s.Count == 0 ? 0 : s[^1], s.Distinct().Count() - 1, doc.RootElement.GetProperty("page").GetDouble());
        }
        string Say((double End, int Steps, double Page) r) => $"moved to {r.End} in {r.Steps} steps, page {r.Page}";

        var drop = await Turn("document.getElementById('drop').scrollTop", 120, 100);
        Check("a drop-down list glides, the page stays", drop.End == 100 && drop.Steps >= 15 && drop.Page == 0, Say(drop));
        var notice = await Turn(Shadow + ".scrollTop", 360, 100);
        Check("a notice built as a web component glides its own list, the page stays", notice.End == 100 && notice.Steps >= 15 && notice.Page == 0, Say(notice));
        var list = await Turn("document.querySelector('#modal .list').scrollTop", 450, 400, setup: "openModal()");
        Check("a dialog's list glides, the page behind it stays", list.End == 100 && list.Steps >= 15 && list.Page == 0, Say(list));
        var behind = await Turn("document.scrollingElement.scrollTop", 900, 600, setup: "openModal()");
        Check("the page behind a dialog that locks it does not move", behind.Page == 0, Say(behind));
        // The wheel already turning when the dialog opens: the page goes no further than the turn before it.
        var opened = await Turn("document.scrollingElement.scrollTop", 900, 600, setup: "setTimeout(openModal, 600)", notches: 4, gapMs: 250);
        Check("a dialog opening while the wheel turns stops the page", opened.Page <= 300, Say(opened));
        var f1 = await Turn(Frame1 + ".scrollY", 650, 120);
        Check("a frame from the same site glides, the page stays", f1.End == 100 && f1.Steps >= 15 && f1.Page == 0, Say(f1));
        var f2 = await Turn("window.__fy", 970, 120);
        Check("a frame from another site glides, the page stays", f2.End == 100 && f2.Steps >= 10 && f2.Page == 0, Say(f2));
        var f1End = await Turn("document.scrollingElement.scrollTop", 650, 120, setup: Frame1 + ".scrollTo(0, 99999)");
        Check("at a frame's end the page moves on, gliding", f1End.End == 100 && f1End.Steps >= 15, Say(f1End));
        var f2End = await Turn("document.scrollingElement.scrollTop", 970, 120, setup: "document.getElementById('f2').contentWindow.postMessage('end', '*')");
        Check("and at the end of a frame from another site", f2End.End == 100 && f2End.Steps >= 15, Say(f2End));
        // A frame that sends hand-overs by itself, as fast as it can: the page moves no faster than a hand on a wheel could.
        var flood = await Turn("document.scrollingElement.scrollTop", 970, 120, setup: "document.getElementById('f2').contentWindow.postMessage('flood', '*')");
        Check("a frame cannot run the page by itself", flood.Page <= 4100, Say(flood));

        w.Settings.SmoothScroll = before;
        MainWindow.ApplySmoothScrollEverywhere();
        await w.CloseTabAsync(tab, remember: false);
    }
}
