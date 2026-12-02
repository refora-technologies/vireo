using System.Windows;
using Spectra.Controls;
using Spectra.Services;

namespace Spectra;

// The browser and the Google-apps widget take turns: closing the last browser window puts it away (hidden, pages alive)
// and brings the widget up; closing the widget brings the browser back. An icon in the notification area says Spectra is
// still there: a click opens the browser, a right-click the widget. "Quit Spectra" (widget options, or the browser menu)
// really ends it.
public partial class MainWindow
{
    private static MainWindow? s_parked;
    private static TrayIcon? s_parkTray;
    /// <summary>Quitting for real: no putting away, every window closes.</summary>
    private static bool s_leaving;

    /// <summary>The browser is put away behind the widget.</summary>
    internal static bool Parked => s_parked is not null;

    /// <summary>The last window is closing: put it away instead, when the widget is on (true = do not close).</summary>
    private bool ParkInsteadOfClosing()
    {
        if (_private || IsApp || EndingSession || s_quitting || s_leaving || SelfTesting || s_windows.Count > 1 || !PrismWidget.SwapOnClose) return false;
        Park();
        return true;
    }

    /// <summary>Hides this window (its tabs stay as they are) and shows the widget in its place.</summary>
    internal void Park()
    {
        if (_private) return;
        SaveSession();
        HideGhost();
        s_parked = this;
        Hide();
        ShowParkTray();
        PrismWidget.ShowWidget();
    }

    /// <summary>The put-away browser comes back (from the widget closing, the tray icon, a link, or another start).</summary>
    internal static void Unpark()
    {
        if (s_parked is not { } w) { LastActive?.BringForward(); return; }
        w.OpenFromOutside(""); // shows it again (see ComeBack) and brings it in front
    }

    /// <summary>Called as this window is shown again: it is no longer put away.</summary>
    private void ComeBack()
    {
        if (s_parked != this) return;
        s_parked = null;
        if (!IsVisible) Show();
        HideParkTray();
    }

    private static void ShowParkTray()
    {
        if (s_parkTray is not null) return;
        s_parkTray = new TrayIcon("Spectra: click for the browser, right-click for Google apps");
        s_parkTray.Clicked += Unpark;
        s_parkTray.RightClicked += PrismWidget.ShowWidget;
    }

    private static void HideParkTray()
    {
        s_parkTray?.Dispose();
        s_parkTray = null;
    }

    /// <summary>Ends Spectra: every window closes (a put-away one is shown first, in case it has a question to ask).</summary>
    internal static void QuitAll()
    {
        s_leaving = true;
        try
        {
            foreach (var w in EveryWindow)
            {
                if (!w.IsVisible) { w.ComeBack(); w.Show(); }
                w.Close();
            }
        }
        finally { s_leaving = false; }
        if (s_windows.Count == 0 && s_apps.Count == 0) HideParkTray();
    }

    private void OnMenuQuit(object sender, RoutedEventArgs e) { MenuPopup.IsOpen = false; QuitAll(); }
}
