namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// Research, only on request (VIREO_STEPS=ambientlab): YouTube's ambient glow as Vireo shows it, with each of Vireo's own
    /// changes to it taken away in turn (the stronger glow and its soft edges, the fine grain), on the same paused frame, at
    /// the top of the page and scrolled to the description. The pictures are compared by eye with another browser's.
    /// </summary>
    private async Task RunAmbientLabAsync()
    {
        var video = Environment.GetEnvironmentVariable("VIREO_AMBIENT_VIDEO") is { Length: > 0 } v ? v : "aqz-KE-bpKQ";
        var at = double.TryParse(Environment.GetEnvironmentVariable("VIREO_AMBIENT_AT"), out var t) ? t : 95;
        w.WindowState = System.Windows.WindowState.Maximized; // a real screen's width: the glow has room beside the player
        await Task.Delay(800);
        var tab = await w.OpenTabAsync($"https://www.youtube.com/watch?v={video}");
        await WaitFor(() => !tab.IsLoading, 30000);
        await Task.Delay(4000);
        // Playing (muted) to a colourful moment, then paused there: every picture shows the same frame.
        await w.EvalAsync(tab, $"(() => {{ const v = document.querySelector('video'); if (!v) return; v.muted = true; v.currentTime = {at}; v.play(); }})()");
        await Task.Delay(5000);
        await w.EvalAsync(tab, "(() => { const v = document.querySelector('video'); if (v) v.pause(); })()");
        await Task.Delay(2500);
        var info = await w.EvalAsync(tab, "(() => { const c = document.getElementById('cinematics'); if (!c) return 'no #cinematics'; const r = c.getBoundingClientRect(); return [...c.querySelectorAll('canvas')].map(x => { const q = x.getBoundingClientRect(); return `${x.className||'canvas'} ${x.width}x${x.height} at ${Math.round(q.left)},${Math.round(q.top)} ${Math.round(q.width)}x${Math.round(q.height)} op ${getComputedStyle(x).opacity}`; }).join(' | ') + ` || host ${Math.round(r.width)}x${Math.round(r.height)} filter ${getComputedStyle(c).filter} op ${getComputedStyle(c).opacity}`; })()");
        Console.WriteLine($"AMBIENT  {info}");
        // What could clip or flatten the glow: every element above it, with its overflow, containment, stacking and filters.
        var chain = await w.EvalAsync(tab, "(() => { const out = []; let e = document.querySelector('#cinematics canvas'); while (e && e !== document.documentElement) { const s = getComputedStyle(e); const r = e.getBoundingClientRect(); out.push(`${e.tagName.toLowerCase()}${e.id ? '#' + e.id : ''}${e.className && typeof e.className === 'string' ? '.' + e.className.split(' ').slice(0,2).join('.') : ''} [${Math.round(r.left)},${Math.round(r.top)} ${Math.round(r.width)}x${Math.round(r.height)}] ov ${s.overflowX}/${s.overflowY} contain ${s.contain} pos ${s.position} z ${s.zIndex} tf ${s.transform === 'none' ? '-' : 'yes'} filt ${s.filter === 'none' ? '-' : s.filter} bg ${s.backgroundColor} iso ${s.isolation} op ${s.opacity}`); e = e.parentElement; } return out.join(' || '); })()");
        Console.WriteLine("AMBIENT CHAIN " + System.Text.Json.JsonSerializer.Deserialize<string>(chain));
        // YouTube's own look of the glow (Vireo's style off for a moment): what Vireo must keep.
        await w.EvalAsync(tab, "(() => { const s = document.getElementById('vireo-ambient'); if (s && s.sheet) s.sheet.disabled = true; window.__vireoGlowOff = true; })()");
        await Task.Delay(1500);
        var own = await w.EvalAsync(tab, "(() => { const c = document.getElementById('cinematics'); return [c, ...c.querySelectorAll('*')].map(e => `${e.tagName.toLowerCase()}${e.className && typeof e.className === 'string' ? '.' + e.className.split(' ').join('.') : ''} filter=${getComputedStyle(e).filter} op=${getComputedStyle(e).opacity} tf=${getComputedStyle(e).transform} mask=${(getComputedStyle(e).maskImage || getComputedStyle(e).webkitMaskImage || '').slice(0, 160)} style=${(e.getAttribute('style') || '').slice(0, 200)}`).join(' || '); })()");
        await w.EvalAsync(tab, "(() => { const s = document.getElementById('vireo-ambient'); if (s && s.sheet) s.sheet.disabled = false; window.__vireoGlowOff = false; })()");
        Console.WriteLine("AMBIENT YOUTUBE-OWN " + own);
        var fitted = await w.EvalAsync(tab, "window.__vireoGlowFit ? window.__vireoGlowFit() : 'no glow script'");
        Console.WriteLine($"AMBIENT FIT {fitted}");
        // A candidate look to try without rebuilding: VIREO_AMBIENT_CSS replaces Vireo's colour style ("e-candidate").
        var css = Environment.GetEnvironmentVariable("VIREO_AMBIENT_CSS") ?? "";

        const string NoGrain = "window.__vireoGlowOff = true;"; // Vireo's reach, fade and grain off (ambient-glow.js)
        const string Grain = "window.__vireoGlowOff = false;";
        const string NoBoost = "(() => { const s = document.getElementById('vireo-ambient'); if (s && s.sheet) s.sheet.disabled = true; })();";
        const string Boost = "(() => { const s = document.getElementById('vireo-ambient'); if (s && s.sheet) s.sheet.disabled = false; })();";
        var modes = new (string Name, string Script)[]
        {
            ("a-vireo-now", Grain + Boost),
            ("c-no-colour", Grain + NoBoost),
            ("d-youtube-own", NoGrain + NoBoost),
        };
        var candidates = css.Split("|||", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var i = 0; i < candidates.Length; i++)
            modes = [.. modes, ($"e{i + 1}-candidate", Grain + NoBoost + "(() => { let s = document.getElementById('vireo-lab'); if (!s) { s = document.createElement('style'); s.id = 'vireo-lab'; document.head.append(s); } s.textContent = " + System.Text.Json.JsonSerializer.Serialize(candidates[i]) + "; })();")];
        var labOff = "(() => { const s = document.getElementById('vireo-lab'); if (s) s.textContent = ''; })();";
        modes = modes.Select(m => m.Name.EndsWith("-candidate") ? m : (m.Name, labOff + m.Script)).ToArray();
        foreach (var (where, scroll) in new[] { ("top", 0), ("desc", 520), ("theatre", 0) })
        {
            if (where == "theatre")
            {
                await w.EvalAsync(tab, "document.querySelector('.ytp-size-button')?.click()");
                await Task.Delay(2500);
                var tchain = await w.EvalAsync(tab, "(() => { const out = []; let e = document.querySelector('#cinematics canvas'); while (e && e !== document.documentElement) { const s = getComputedStyle(e); const r = e.getBoundingClientRect(); out.push(`${e.tagName.toLowerCase()}${e.id ? '#' + e.id : ''} [${Math.round(r.left)},${Math.round(r.top)} ${Math.round(r.width)}x${Math.round(r.height)}] ov ${s.overflowX}/${s.overflowY} clip ${s.clipPath} contain ${s.contain}`); e = e.parentElement; } return out.join(' || '); })()");
                Console.WriteLine("AMBIENT THEATRE " + tchain);
            }
            await w.EvalAsync(tab, $"window.scrollTo(0, {scroll})");
            await Task.Delay(1500);
            foreach (var (name, script) in modes)
            {
                await w.EvalAsync(tab, script);
                await Task.Delay(1800); // the glow is fitted again within a second
                await Shot($"ambient-{where}-{name}");
            }
        }
        await w.EvalAsync(tab, Grain + Boost);
        w.WindowState = System.Windows.WindowState.Normal;
        Check("the ambient pictures are taken", true);
    }
}
