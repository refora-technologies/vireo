using Android.Views;
using Android.Widget;
using Spectra.Services;

namespace Spectra.Mobile;

/// <summary>
/// Updates as you see them: a dot on the menu button while a new version waits, one line above the dock the first time it
/// is found (Update opens Settings > About, with its notes), Settings kept current while it downloads, and "What's new"
/// once after updating (from the notes built into this version, so it needs no network).
/// </summary>
public sealed partial class BrowserActivity
{
    private static Version? s_announced;
    private View? _menuDot;

    private void StartUpdateWatch()
    {
        Updater.Changed += OnUpdateChanged;
        RunOnUiThread(PaintMenuDot);
    }

    private void StopUpdateWatch() => Updater.Changed -= OnUpdateChanged;

    private void OnUpdateChanged() => RunOnUiThread(() =>
    {
        PaintMenuDot();
        if (_hub is { IsOpen: true, Current: Hub.Section.Settings } hub) Push(hub.View, SettingsPage.Data());
        if (Updater.State == Updater.Stage.Available && Updater.LatestVersion is { } v && s_announced != v)
        {
            s_announced = v;
            Say($"Spectra {Updater.Label(v)} is out", "Update", OpenAbout);
        }
    });

    /// <summary>Settings, at Spectra's own card (its notes and Download).</summary>
    public void OpenAbout()
    {
        Open(PageAssets.SettingsPage);
        _root.PostDelayed(() => { if (_hub is { IsOpen: true, Current: Hub.Section.Settings } hub) Push(hub.View, new { t = "jump", to = "spectra" }); }, 500);
    }

    /// <summary>The small dot on the menu button while a new version waits (so you know without opening Settings).</summary>
    private void PaintMenuDot()
    {
        if (_menuButton is null) return;
        if (_menuDot is not null) _menuButton.RemoveView(_menuDot);
        _menuDot = null;
        if (!Updater.Waiting) return;
        var dot = new View(this);
        dot.SetBackgroundDrawable(Ui.Round(this, Ui.Sig, 5));
        _menuButton.AddView(dot, new FrameLayout.LayoutParams(Ui.Dp(this, 10), Ui.Dp(this, 10), GravityFlags.Top | GravityFlags.End) { TopMargin = Ui.Dp(this, 10), RightMargin = Ui.Dp(this, 10) });
        _menuDot = dot;
    }

    /// <summary>"What's new", once, the first time this version opens after an update (never on a fresh install).</summary>
    private void MaybeShowWhatsNew()
    {
        var s = App.Settings;
        var version = Updater.Label(Updater.Current(this));
        if (s.WhatsNewSeen == version) return;
        var fresh = s.IsNew || s.WhatsNewSeen.Length == 0 && s.WelcomeSeen <= 1 && _tabs.Any(t => t.Url == PageAssets.Welcome);
        s.WhatsNewSeen = version;
        s.Commit();
        if (fresh) return;
        var points = ReleaseNotes.Highlights(ReleaseNotes.Parse(ReleaseNotes.Bundled()), 3, first: ["On the phone", "Shred"]);
        if (points.Count == 0) return;
        _root.PostDelayed(() =>
        {
            var sheet = new Sheet(this);
            sheet.Add(Ui.Label(this, "What's new", 22, Ui.Text, Ui.SemiBold(this), 28));
            var ver = Ui.Label(this, $"Spectra {version}", 12, Ui.Muted, Ui.MonoMedium(this), 16);
            ver.SetPadding(0, Ui.Dp(this, 2), 0, Ui.Dp(this, 8));
            sheet.Add(ver);
            foreach (var p in points)
            {
                var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
                row.SetPadding(0, Ui.Dp(this, 6), 0, Ui.Dp(this, 6));
                row.AddView(Ui.Label(this, "•", 14, Ui.Muted, null, 21), new LinearLayout.LayoutParams(Ui.Dp(this, 16), ViewGroup.LayoutParams.WrapContent));
                row.AddView(Ui.Label(this, p, 14, Ui.Text, null, 21), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
                sheet.Add(row);
            }
            var got = Dialogs.Button(this, "Got it", primary: true);
            got.Click += (_, _) => sheet.Close();
            var gotBox = new FrameLayout(this);
            gotBox.SetPadding(0, Ui.Dp(this, 16), 0, 0);
            gotBox.AddView(got, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 48)));
            sheet.Add(gotBox);
            var all = Ui.Label(this, "All notes", 14, Ui.SigText, Ui.SemiBold(this), 20);
            all.Gravity = GravityFlags.Center;
            all.SetPadding(0, Ui.Dp(this, 14), 0, Ui.Dp(this, 6));
            all.Clickable = true;
            all.Click += (_, _) => { sheet.Close(); NewTab($"{Updater.ReleasesPage}/tag/v{version}"); };
            sheet.Add(all);
            sheet.Show();
        }, 900);
    }
}
