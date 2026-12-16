namespace Vireo.Services;

/// <summary>
/// The bars' first source: the playing page measures its own sound. Vireo runs <see cref="Start"/> in the playing tab every
/// 2 seconds while Apps shows bars; the page takes a copy of the media element's sound (captureStream, which does not
/// change what you hear), reads it with the browser's own analyser, and sends Vireo only 24 band levels in dB about 30
/// times a second ({t:"lv", b:[...]}). Nothing is recorded and no microphone is used. It stops by itself 5 seconds after
/// Vireo stops asking, or at once with <see cref="Stop"/>. It answers how it went: "on", or why not ("none", "blocked",
/// "no-audio", "suspended", "silent"), and then the volume mixer's meter (SoundMeter) is used instead.
/// </summary>
internal static class PageLevels
{
    internal const string Start = """
        (() => {
          const V = window.__vireoLevels || (window.__vireoLevels = {});
          V.until = Date.now() + 5000;
          const stop = () => { clearInterval(V.timer); V.timer = 0; try { V.src && V.src.disconnect(); } catch {} try { V.ctx && V.ctx.close(); } catch {} V.ctx = V.src = V.stream = V.el = null; };
          V.stop = stop;
          const m = [...document.querySelectorAll('video, audio')].filter(x => !x.paused && !x.ended && x.readyState > 1)
            .sort((a, b) => (b.videoWidth || 0) - (a.videoWidth || 0))[0] || null;
          if (!m) { stop(); return 'none'; }
          if (V.el === m && V.ctx && V.stream && V.stream.getAudioTracks().some(t => t.readyState === 'live')) return V.state || 'on';
          stop();
          let stream;
          try { stream = (m.captureStream || m.mozCaptureStream).call(m); } catch (e) { return V.state = 'blocked'; }
          if (!stream || !stream.getAudioTracks().length) return V.state = 'no-audio';
          let ctx, src, an;
          try {
            ctx = new AudioContext();
            an = ctx.createAnalyser(); an.fftSize = 2048; an.smoothingTimeConstant = .5;
            src = ctx.createMediaStreamSource(stream); src.connect(an);
            ctx.resume().catch(() => {});
          } catch (e) { try { ctx && ctx.close(); } catch {} return V.state = 'blocked'; }
          Object.assign(V, { el: m, ctx, src, stream, quiet: 0, waits: 0, state: 'on' });
          const NB = 24, edges = Array.from({ length: NB + 1 }, (_, i) => 40 * (14000 / 40) ** (i / NB)), buf = new Float32Array(an.frequencyBinCount);
          V.timer = setInterval(() => {
            if (Date.now() > V.until || m.paused) { stop(); return; }
            if (ctx.state !== 'running') { if (++V.waits > 12) V.state = 'suspended'; return; }
            an.getFloatFrequencyData(buf);
            const hz = ctx.sampleRate / 2 / buf.length, out = [];
            let loud = -120;
            for (let b = 0; b < NB; b++) {
              const lo = Math.max(1, Math.floor(edges[b] / hz)), hi = Math.max(lo, Math.min(buf.length - 1, Math.floor(edges[b + 1] / hz)));
              let p = 0; for (let k = lo; k <= hi; k++) p += Number.isFinite(buf[k]) ? 10 ** (buf[k] / 10) : 0;
              const db = Math.max(-120, Math.min(0, 10 * Math.log10(p / (hi - lo + 1) + 1e-12)));
              out.push(Math.round(db * 10) / 10); loud = Math.max(loud, db);
            }
            V.quiet = loud < -110 ? V.quiet + 1 : 0;
            V.state = V.quiet > 60 ? 'silent' : 'on'; // two seconds of nothing while it plays: protected sound, measured elsewhere
            try { chrome.webview.postMessage({ t: 'lv', b: out }); } catch {}
          }, 33);
          return 'on';
        })()
        """;

    internal const string Stop = "(() => { try { window.__vireoLevels && window.__vireoLevels.stop && window.__vireoLevels.stop(); } catch {} return 'off'; })()";

    /// <summary>The page's answer, cleaned: "on" or the reason it could not.</summary>
    internal static string Answer(string? json)
    {
        var s = (json ?? "").Trim().Trim('"');
        return s is "on" or "none" or "blocked" or "no-audio" or "suspended" or "silent" ? s : "failed";
    }

    /// <summary>A levels message from the page made safe: exactly 24 numbers, each between -120 and 0 dB; else null.</summary>
    internal static float[]? Clean(System.Text.Json.JsonElement b)
    {
        if (b.ValueKind != System.Text.Json.JsonValueKind.Array || b.GetArrayLength() != SoundBands.Count) return null;
        var out_ = new float[SoundBands.Count];
        var i = 0;
        foreach (var v in b.EnumerateArray())
        {
            if (v.ValueKind != System.Text.Json.JsonValueKind.Number || !v.TryGetDouble(out var d) || double.IsNaN(d)) return null;
            out_[i++] = (float)Math.Clamp(d, SoundBands.Silent, 0);
        }
        return out_;
    }
}
