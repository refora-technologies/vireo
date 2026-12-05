using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using AndroidX.WebKit;
using Vireo.Services;

namespace Vireo.Mobile;

/// <summary>
/// A site's own choices and the page's extras, as on desktop: camera, microphone and location remembered per site (Allow,
/// Once, Block), muting a tab or a whole site, adding a site to the home screen, a playing video as a floating window, and
/// translating a page.
/// </summary>
public sealed partial class BrowserActivity
{
    public enum Ask { Camera, Microphone, Location }

    private static SitePermission Get(SitePrefs p, Ask k) => k switch { Ask.Camera => p.Camera, Ask.Microphone => p.Microphone, _ => p.Location };
    private static SitePrefs Set(SitePrefs p, Ask k, SitePermission v) => k switch
    {
        Ask.Camera => p with { Camera = v },
        Ask.Microphone => p with { Microphone = v },
        _ => p with { Location = v },
    };

    /// <summary>
    /// A site asks for the camera, the microphone or the location. What you chose for it before is used (never in a private
    /// tab, which asks every time and remembers nothing); otherwise: Allow (remembered), Once, or Block (remembered).
    /// </summary>
    public void AskSitePermission(Tab tab, string url, Ask[] kinds, string what, string[] androidPermissions, Action<bool> done)
    {
        var site = Sites.Short(url);
        if (!tab.Private)
        {
            var prefs = SiteSettings.For(App.Settings, url);
            if (kinds.Any(k => Get(prefs, k) == SitePermission.Block)) { done(false); return; }
            if (kinds.All(k => Get(prefs, k) == SitePermission.Allow)) { GrantAndroid(androidPermissions, done); return; }
        }
        void Remember(SitePermission v)
        {
            if (tab.Private) return;
            SiteSettings.Change(App.Settings, url, p => kinds.Aggregate(p, (q, k) => Set(q, k, v)));
            App.Settings.Commit();
        }
        RunOnUiThread(() => Dialogs.Choose3($"Allow {site} to {what}?",
            tab.Private ? "Only for now: a private tab remembers nothing." : "Allow and Block are remembered for this site; change them in Page info.",
            ("Block", () => { Remember(SitePermission.Block); done(false); }),
            ("Once", () => GrantAndroid(androidPermissions, done)),
            (tab.Private ? "Allow" : "Allow", () => { Remember(SitePermission.Allow); GrantAndroid(androidPermissions, done); }),
            () => done(false)));
    }

    /// <summary>The phone's own permission, asked only when Vireo does not have it yet.</summary>
    private void GrantAndroid(string[] androidPermissions, Action<bool> done)
    {
        var missing = androidPermissions.Where(p => CheckSelfPermission(p) != Permission.Granted).ToArray();
        if (missing.Length == 0) { done(true); return; }
        _permissionDone?.Invoke(false);
        _permissionDone = done;
        RequestPermissions(missing, 45);
    }

    /// <summary>What a site was allowed or blocked, for Page info: (kind, its name, the choice).</summary>
    private static List<(Ask Kind, string Name, SitePermission Choice)> RememberedPermissions(string url)
    {
        var p = SiteSettings.For(App.Settings, url);
        var list = new List<(Ask, string, SitePermission)>();
        if (p.Camera != SitePermission.Ask) list.Add((Ask.Camera, "Camera", p.Camera));
        if (p.Microphone != SitePermission.Ask) list.Add((Ask.Microphone, "Microphone", p.Microphone));
        if (p.Location != SitePermission.Ask) list.Add((Ask.Location, "Location", p.Location));
        return list;
    }

    private static void ForgetPermission(string url, Ask kind)
    {
        SiteSettings.Change(App.Settings, url, p => Set(p, kind, SitePermission.Ask));
        App.Settings.Commit();
    }

    // ---- Sound: a tab, or every tab of a site ----

    public static bool CanMute => WebViewFeature.IsFeatureSupported(WebViewFeature.MuteAudio);
    public static bool SiteMuted(string url) => SiteSettings.For(App.Settings, url).Muted;

    /// <summary>The tab's page plays no sound while the tab, or its site, is muted.</summary>
    public void ApplyMute(Tab tab)
    {
        if (tab.View is not { } v || !CanMute) return;
        try { WebViewCompat.SetAudioMuted(v, tab.Muted || SiteMuted(tab.Url)); } catch (Exception e) { Crash.Log("muting", e); }
    }

    public void ToggleTabMute(Tab tab)
    {
        tab.Muted = !(tab.Muted || SiteMuted(tab.Url));
        if (!tab.Muted && SiteMuted(tab.Url)) SetSiteMuted(tab.Url, false);
        ApplyMute(tab);
        Say(tab.Muted ? "Tab muted" : "Sound on");
    }

    public void SetSiteMuted(string url, bool muted)
    {
        SiteSettings.Change(App.Settings, url, p => p with { Muted = muted });
        App.Settings.Commit();
        foreach (var t in _tabs.Where(t => SiteSettings.KeyOf(t.Url) == SiteSettings.KeyOf(url))) { if (!muted) t.Muted = false; ApplyMute(t); }
    }

    // ---- Add to home screen ----

    /// <summary>The site as an icon on the phone's home screen (Android asks where to put it); it opens in Vireo.</summary>
    public void AddToHomeScreen(Tab tab)
    {
        try
        {
            var sm = (ShortcutManager?)GetSystemService(Java.Lang.Class.FromType(typeof(ShortcutManager)));
            if (sm is null || !sm.IsRequestPinShortcutSupported) { Say("This home screen does not take shortcuts"); return; }
            var name = tab.Title.Length > 0 ? tab.Title : Sites.Short(tab.Url);
            if (name.Length > 40) name = name[..40];
            var intent = new Intent(Intent.ActionView, Android.Net.Uri.Parse(tab.Url)).SetClass(this, typeof(BrowserActivity));
            var info = new ShortcutInfo.Builder(this, "site:" + SiteSettings.KeyOf(tab.Url) + ":" + Math.Abs(tab.Url.GetHashCode()))
                .SetShortLabel(name).SetIcon(HomeIcon(tab)).SetIntent(intent).Build();
            sm.RequestPinShortcut(info, null);
        }
        catch (Exception e) { Crash.Log("add to home screen", e); Say("The shortcut could not be added"); }
    }

    /// <summary>The site's icon on a round plate in the look's surface (or Vireo's when the site has none).</summary>
    private Android.Graphics.Drawables.Icon HomeIcon(Tab tab)
    {
        if (tab.Favicon is not { IsRecycled: false } fav) return Android.Graphics.Drawables.Icon.CreateWithResource(this, Resource.Mipmap.appicon)!;
        const int size = 192;
        var bmp = Bitmap.CreateBitmap(size, size, Bitmap.Config.Argb8888!)!;
        var c = new Canvas(bmp);
        c.DrawCircle(size / 2f, size / 2f, size / 2f, new Paint(PaintFlags.AntiAlias) { Color = Color.White });
        var inner = (int)(size * 0.56);
        var at = (size - inner) / 2;
        c.DrawBitmap(fav, null, new Rect(at, at, at + inner, at + inner), new Paint(PaintFlags.FilterBitmap | PaintFlags.AntiAlias));
        return Android.Graphics.Drawables.Icon.CreateWithAdaptiveBitmap(bmp)!;
    }

    // ---- Floating video (picture in picture) ----

    /// <summary>A playing video can float: the page's main video fills the screen, then Vireo becomes a small window over other apps.</summary>
    public static bool CanFloat => OperatingSystem.IsAndroidVersionAtLeast(26) && (VireoApp.Instance.PackageManager?.HasSystemFeature(PackageManager.FeaturePictureInPicture) ?? false);
    private Tab? _floating;

    private const string FloatScript = """
        (() => {
          let best = null, area = 0;
          for (const v of document.querySelectorAll('video')) { const r = v.getBoundingClientRect(), a = r.width * r.height; if (a > area) { best = v; area = a; } }
          if (!best) return '';
          const w = best.videoWidth || 16, h = best.videoHeight || 9;
          best.dataset.vireoFloat = best.getAttribute('style') || '';
          best.style.cssText = 'position:fixed!important;inset:0!important;width:100vw!important;height:100vh!important;z-index:2147483647!important;background:#000!important;object-fit:contain!important;max-width:none!important;max-height:none!important;transform:none!important';
          if (best.paused) { const p = best.play(); if (p && p.catch) p.catch(() => {}); }
          return w + 'x' + h;
        })()
        """;

    private const string UnfloatScript = """
        (() => { for (const v of document.querySelectorAll('video[data-vireo-float]')) { v.setAttribute('style', v.dataset.vireoFloat); delete v.dataset.vireoFloat; } })()
        """;

    public void FloatVideo(Tab tab)
    {
        if (!CanFloat || tab.View is not { } view) return;
        view.EvaluateJavascript(FloatScript, new JsResult(raw => RunOnUiThread(() =>
        {
            var size = (raw ?? "").Trim('"');
            if (size.Length == 0) { Say("No video on this page"); return; }
            var parts = size.Split('x');
            int.TryParse(parts[0], out var w); int.TryParse(parts.ElementAtOrDefault(1), out var h);
            if (w <= 0 || h <= 0) { w = 16; h = 9; }
            // Android takes shapes between 2.39:1 and 1:2.39.
            var ratio = Math.Clamp((double)w / h, 1 / 2.39, 2.39);
            _floating = tab;
            HideChromeForFloat(true);
            try
            {
                var args = new PictureInPictureParams.Builder().SetAspectRatio(new Android.Util.Rational((int)(ratio * 1000), 1000))!.Build()!;
                if (!EnterPictureInPictureMode(args)) { EndFloat(); Say("Floating video is off for Vireo in the phone's settings"); }
            }
            catch (Exception e) { Crash.Log("floating video", e); EndFloat(); Say("The video could not float"); }
        })));
    }

    /// <summary>A video playing full screen floats by itself when you leave Vireo (as other browsers do).</summary>
    protected override void OnUserLeaveHint()
    {
        base.OnUserLeaveHint();
        if (!CanFloat || _fullscreen.Visibility != Android.Views.ViewStates.Visible || _active is not { Playing: true }) return;
        try { EnterPictureInPictureMode(new PictureInPictureParams.Builder().SetAspectRatio(new Android.Util.Rational(16, 9))!.Build()!); }
        catch (Exception e) { Crash.Log("floating video on leaving", e); }
    }

    public override void OnPictureInPictureModeChanged(bool isInPictureInPictureMode, Android.Content.Res.Configuration? newConfig)
    {
        base.OnPictureInPictureModeChanged(isInPictureInPictureMode, newConfig);
        if (!isInPictureInPictureMode) EndFloat();
    }

    private void EndFloat()
    {
        HideChromeForFloat(false);
        if (_floating?.View is { } v) v.EvaluateJavascript(UnfloatScript, null);
        _floating = null;
    }

    /// <summary>While floating only the video shows: the bar and the rest step aside.</summary>
    private void HideChromeForFloat(bool hide)
    {
        var state = hide ? Android.Views.ViewStates.Gone : Android.Views.ViewStates.Visible;
        _barBox.Visibility = state;
        _found.Visibility = hide ? Android.Views.ViewStates.Gone : _found.Visibility;
        PageBottom(hide ? 0 : _compact ? StripHeight : BarHeight); // the page fills the small window
    }

    // ---- Translate ----

    /// <summary>
    /// The page in the phone's language, through a translation service (Android's engine has no translator of its own).
    /// Its address goes to that service, so this is said once before the first time; never for a private tab.
    /// </summary>
    public void TranslatePage(Tab tab)
    {
        if (tab.Private) { Say("Translating is not offered in private tabs: the page's address would leave the phone"); return; }
        // A page on this phone or the home network: no service could reach it, and its address stays here.
        if (!Uri.TryCreate(tab.Url, UriKind.Absolute, out var page) || page.IsLoopback || page.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || (System.Net.IPAddress.TryParse(page.Host, out var ip) && (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.GetAddressBytes() is [10, ..] or [192, 168, ..] or [172, >= 16 and <= 31, ..] or [169, 254, ..])))
        { Say("This page is only on your phone or network: it cannot be translated"); return; }
        void Go()
        {
            var lang = Java.Util.Locale.Default.Language ?? "en";
            var url = $"https://translate.google.com/translate?sl=auto&tl={Uri.EscapeDataString(lang)}&u={Uri.EscapeDataString(tab.Url)}";
            tab.View?.LoadUrl(url);
        }
        if (App.Settings.TranslateNoticeSeen) { Go(); return; }
        Dialogs.Confirm("Translate this page?", "The page's address is sent to Google Translate, which shows it in your phone's language. Pages you are signed in to may not translate.", "Translate", ok =>
        {
            if (!ok) return;
            App.Settings.TranslateNoticeSeen = true;
            App.Settings.Commit();
            Go();
        });
    }
}
