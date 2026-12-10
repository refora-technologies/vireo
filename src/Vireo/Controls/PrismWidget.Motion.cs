using System.Text.Json.Nodes;
using Vireo.Services;

namespace Vireo.Controls;

// The widget opens and goes softly. Its content fades in as it settles from 96.5% and 6 px lower to its place (260 ms, ease
// out); going, it fades out quicker as it sinks to 97% (190 ms, ease in), then the window hides. The motion is in the page
// (bridge.js): a fade of the whole window was tried (DWM's layered-window alpha) but a layered window loses its acrylic
// backdrop and its WebView stops drawing, so the acrylic stays put and only what is on it moves. A show during a hide takes
// over (they never stack). With fewer animations in Windows (or prefers-reduced-motion in the page) it simply appears and
// goes. Moving between mini mode and the browser it fades too, as GoogleAP did, while the browser minimizes or restores.
internal sealed partial class PrismWidget
{
    internal const double EnterMs = 260, ExitMs = 190;

    /// <summary>Counts motions: a newer one takes over and an older pending hide does nothing.</summary>
    private int _motion;
    /// <summary>Fading out: about to hide (it counts as gone already, see IsShowing).</summary>
    private bool _hiding;

    /// <summary>The motion is skipped: Windows shows fewer animations.</summary>
    private static bool Instant => Motion.Reduced;

    /// <summary>The widget appears: its content fades in and settles into place (or simply shows, without motion).</summary>
    private void Enter()
    {
        ++_motion;
        _hiding = false;
        PostMotion(Instant ? "reset" : "enter", EnterMs);
    }

    /// <summary>The widget goes: its content fades out as it sinks a little, then the window hides.</summary>
    private void SoftHide()
    {
        if (!IsVisible || _hiding) return;
        Post(new JsonObject { ["event"] = "hiding" }); // the page goes back to its home view (Favorites) for next time
        var token = ++_motion;
        if (Instant || !_pageReady.Task.IsCompleted)
        {
            Hide();
            PostMotion("reset");
            return;
        }
        _hiding = true;
        PostMotion("exit", ExitMs);
        // The page's own fade takes ExitMs; the window hides once it has (the page stays faded, ready to come in again).
        _ = Task.Delay(TimeSpan.FromMilliseconds(ExitMs + 30)).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
        {
            if (token != _motion || !_hiding || _closing) return; // shown again meanwhile
            _hiding = false;
            Hide();
        }), TaskScheduler.Default);
    }

    /// <summary>Tells the page to settle in ("enter"), sink away ("exit") or stand still, fully shown ("reset"); see bridge.js.</summary>
    private void PostMotion(string phase, double ms = 0) =>
        Post(new JsonObject { ["event"] = "motion", ["data"] = new JsonObject { ["phase"] = phase, ["ms"] = ms } });

    /// <summary>For tests: the widget is fading out right now.</summary>
    internal static bool HidingForTest => s_one?._hiding == true;
}
