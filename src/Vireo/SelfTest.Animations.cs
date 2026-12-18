using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// Every animation, measured: how many frames were drawn while it ran, and the longest wait between two of them. A smooth
    /// animation draws a frame every 16.7 ms (60 a second); a long gap is a visible stutter. Results go to animations.json.
    /// </summary>
    /// <summary>A frame's fingerprint: every 6th pixel of every 6th row, mixed (two frames that look the same give the same).</summary>
    private static long Sample(System.Drawing.Bitmap bmp)
    {
        var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            long h = 1469598103934665603;
            var row = new int[bmp.Width];
            for (var y = 0; y < bmp.Height; y += 6)
            {
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, bmp.Width);
                for (var x = 0; x < bmp.Width; x += 6) h = (h ^ row[x]) * 1099511628211;
            }
            return h;
        }
        finally { bmp.UnlockBits(data); }
    }

    private async Task RunAnimationStepsAsync()
    {
        // Every job the window's thread runs that takes longer than about a frame, with the code it ran: what makes frames late.
        var slow = new System.Collections.Concurrent.ConcurrentDictionary<string, (int Count, double WorstMs, double TotalMs)>();
        var startedAt = new Dictionary<System.Windows.Threading.DispatcherOperation, long>();
        var hooks = w.Dispatcher.Hooks;
        void Started(object? s, System.Windows.Threading.DispatcherHookEventArgs e) => startedAt[e.Operation] = Stopwatch.GetTimestamp();
        void Completed(object? s, System.Windows.Threading.DispatcherHookEventArgs e)
        {
            if (!startedAt.Remove(e.Operation, out var t0)) return;
            var ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            if (ms < 12) return;
            var field = typeof(System.Windows.Threading.DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var d = field?.GetValue(e.Operation) as Delegate;
            var name = d is null ? $"({e.Operation.Priority})" : $"{d.Method.DeclaringType?.FullName}.{d.Method.Name} ({e.Operation.Priority})";
            // A window message handled through WPF: which message, for which kind of window.
            var args = typeof(System.Windows.Threading.DispatcherOperation).GetField("_args", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(e.Operation);
            if (args is not null)
            {
                var t = args.GetType();
                var msg = t.GetField("msg", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(args);
                if (msg is not null) name += $" msg 0x{Convert.ToInt32(msg):X4}";
                else if (args is Action act)
                {
                    var box = act.Target?.GetType();
                    var machine = box?.GetGenericArguments().LastOrDefault() ?? box;
                    name += $" resuming {machine?.DeclaringType?.Name}.{machine?.Name}";
                }
                else name += $" args {t.Name}";
            }
            slow.AddOrUpdate(name, (1, ms, ms), (_, v) => (v.Count + 1, Math.Max(v.WorstMs, ms), v.TotalMs + ms));
        }
        hooks.OperationStarted += Started;
        hooks.OperationCompleted += Completed;

        var page = await w.OpenTabAsync(baseUrl + "/pages/file.html");
        await WaitFor(() => !page.IsLoading);
        await Task.Delay(800);
        var results = new List<object>();

        async Task Measure(string name, Action start, int ms, Action? after = null)
        {
            // Warm: the first time anything is drawn costs more than it ever will again.
            await Task.Delay(400);
            // The frames Windows' compositor actually shows of the window (as a screen recorder sees them), each read as a
            // sample of its pixels: a frame that differs from the one before is a step of the animation.
            var clock = Stopwatch.StartNew();
            var watch = Host.WindowCapture.WatchAsync(w.Handle, ms + 450, Sample);
            await Task.Delay(250); // the recording has started (its first frame is the window as it is)
            var began = clock.Elapsed.TotalMilliseconds;
            _ = w.Shell.CoreWebView2!.ExecuteScriptAsync($"(()=>{{const t=[];const end=performance.now()+{ms};const f=n=>{{t.push(n);if(n<end)requestAnimationFrame(f);else window.__raf=t;}};requestAnimationFrame(f);}})()");
            start();
            var frames = await watch;
            var raf = System.Text.Json.JsonSerializer.Deserialize<double[]>(System.Text.Json.JsonSerializer.Deserialize<string>(await w.Shell.CoreWebView2!.ExecuteScriptAsync("JSON.stringify(window.__raf||[])"))!) ?? [];
            var rafGaps = raf.Zip(raf.Skip(1), (a, b) => b - a).ToList();
            Console.WriteLine($"RAF   {name,-22} {raf.Length,3} frames, worst {(rafGaps.Count > 0 ? rafGaps.Max() : 0),5:0.0} ms, {rafGaps.Count(g => g > 25)} late");
            after?.Invoke();
            // The recorder's clock started a moment after this one; near enough (a few ms) for where the motion starts.
            var changes = new List<double>();
            for (var i = 1; i < frames.Count; i++)
                if (frames[i].Seen != frames[i - 1].Seen) changes.Add(frames[i].Ms);
            var gaps = new List<double>();
            for (var i = 1; i < changes.Count; i++) gaps.Add(changes[i] - changes[i - 1]);
            var first = changes.Count == 0 ? ms : Math.Max(0, changes[0] - began);
            var motion = gaps;
            var worstMotion = motion.Count == 0 ? 0 : motion.Max();
            var janky = motion.Count(g => g > 25); // a frame shown late enough to be seen as a stutter
            var spanMs = changes.Count < 2 ? 0 : changes[^1] - changes[0];
            Console.WriteLine($"ANIM  {name,-22} {changes.Count,3} frames over {spanMs,4:0} ms, starts after {first,5:0.0} ms, worst gap while moving {worstMotion,5:0.0} ms, {janky} late frames");
            results.Add(new { name, frames = changes.Count, spanMs = Math.Round(spanMs), firstMs = Math.Round(first, 1), worstMotionMs = Math.Round(worstMotion, 1), janky });
            await Task.Delay(300);
        }

        // Checks only: the start page with a plain background (VIREO_ANIM_BG=plain), to see what its picture costs a new tab.
        if (Environment.GetEnvironmentVariable("VIREO_ANIM_BG") is { Length: > 0 } bg)
        {
            w.Settings.StartPage.Background = bg;
            w.Settings.Commit();
            w.RemakeSpareForTest();
            await WaitFor(() => w.HasSpareForTest, 8000);
            await Task.Delay(1000);
        }
        var rounds = int.TryParse(Environment.GetEnvironmentVariable("VIREO_ANIM_ROUNDS"), out var r) ? r : 5;
        for (var round = 0; round < rounds; round++)
        {
            // The yardstick: a box sliding on the compositor alone (nothing for the interface's thread to do), so what the
            // recorder can see at best on this computer; and the interface's own frames (requestAnimationFrame) meanwhile.
            await Measure("yardstick (compositor)", () => _ = w.Shell.CoreWebView2!.ExecuteScriptAsync(
                "(()=>{const b=document.createElement('div');b.style.cssText='position:fixed;left:40px;top:200px;width:200px;height:200px;background:#c33;z-index:99';b.setAttribute('data-over','');document.body.append(b);" +
                "b.animate([{transform:'none'},{transform:'translateX(600px)'}],{duration:400}).finished.then(()=>b.remove());})()"), 420);
            await Measure("side panel opens", () => w.ShowDownloads(), 420);
            await Measure("side panel closes", () => w.CloseDrawer(), 380);
            await Measure("menu opens", () => w.ShowMenu(), 320, () => w.HideMenu());
            await Measure("notice appears", () => { w.ForegroundForTest = true; w.ShowToast("Download finished", "report.pdf"); }, 400, () => w.ForegroundForTest = null);
            Models.BrowserTab? added = null;
            Console.WriteLine($"INFO  round {round + 1}: spare start page ready {w.HasSpareForTest}");
            await Measure("tab opens", () => { _ = w.OpenTabAsync(null).ContinueWith(t => added = t.Result, TaskScheduler.FromCurrentSynchronizationContext()); }, 400);
            if (added is not null) await Measure("tab closes", () => _ = w.CloseTabAsync(added), 380);
        }
        // The small popups that settle open (surface tension): the address bar's list, the find bar, the zoom note.
        for (var round = 0; round < Math.Min(rounds, 3); round++)
        {
            await Measure("suggestions open", () => w.TypeInAddress("file"), 360, () => w.TypeInAddress(""));
            await Measure("find bar opens", () => w.ShowFind(), 360, () => w.CloseFind());
            await Measure("zoom note opens", () => w.HandleShortcut(System.Windows.Input.Key.OemPlus, System.Windows.Input.ModifierKeys.Control), 360,
                () => w.HandleShortcut(System.Windows.Input.Key.D0, System.Windows.Input.ModifierKeys.Control));
            await WaitFor(() => !w.ZoomNoteShowing, 4000);
        }
        w.SetTabSide(TabSide.Left);
        await Task.Delay(800);
        for (var round = 0; round < rounds; round++)
        {
            await Measure("side tabs fold", () => w.ToggleCollapse(), 400);
            await Measure("side tabs unfold", () => w.ToggleCollapse(), 400);
        }
        w.SetTabSide(TabSide.Top);
        await Task.Delay(500);
        await w.CloseTabAsync(page);
        hooks.OperationStarted -= Started;
        hooks.OperationCompleted -= Completed;
        foreach (var (name, v) in slow.OrderByDescending(kv => kv.Value.TotalMs).Take(15))
            Console.WriteLine($"SLOW  {v.Count,4}x  worst {v.WorstMs,6:0.0} ms  total {v.TotalMs,7:0} ms  {name}");
        File.WriteAllText(Path.Combine(outDir, "animations.json"), System.Text.Json.JsonSerializer.Serialize(results));
    }
}
