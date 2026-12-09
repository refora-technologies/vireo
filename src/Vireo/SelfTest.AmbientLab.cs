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

        const string NoGrain = "(() => { const s = document.getElementById('vireo-ambient-grain'); if (s && s.sheet) s.sheet.disabled = true; })();";
        const string Grain = "(() => { const s = document.getElementById('vireo-ambient-grain'); if (s && s.sheet) s.sheet.disabled = false; })();";
        const string NoBoost = "(() => { const s = document.getElementById('vireo-ambient'); if (s && s.sheet) s.sheet.disabled = true; })();";
        const string Boost = "(() => { const s = document.getElementById('vireo-ambient'); if (s && s.sheet) s.sheet.disabled = false; })();";
        var modes = new (string Name, string Script)[]
        {
            ("a-vireo-now", Grain + Boost),
            ("b-no-grain", NoGrain + Boost),
            ("c-no-boost", Grain + NoBoost),
            ("d-youtube-own", NoGrain + NoBoost),
        };
        foreach (var (where, scroll) in new[] { ("top", 0), ("desc", 520) })
        {
            await w.EvalAsync(tab, $"window.scrollTo(0, {scroll})");
            await Task.Delay(1500);
            foreach (var (name, script) in modes)
            {
                await w.EvalAsync(tab, script);
                await Task.Delay(1200);
                await Shot($"ambient-{where}-{name}");
            }
        }
        await w.EvalAsync(tab, Grain + Boost);
        Check("the ambient pictures are taken", true);
    }
}
