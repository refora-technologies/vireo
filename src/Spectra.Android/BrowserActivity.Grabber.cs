using System.Text.Json;
using Spectra.Downloads;
using Spectra.Media;
using Spectra.Models;
using Spectra.Services;

namespace Spectra.Mobile;

public sealed partial class BrowserActivity
{
    private Tab? _grabTab;
    private List<PageGrab.Row> _grabRows = [];
    private GrabberOverlay? _grabber;

    /// <summary>Every picture, video, document and archive on the page, shown as itself (grabber.html); the ticked ones are downloaded.</summary>
    public void ShowGrabber()
    {
        if (_active is not { View: { } view } tab) return;
        view.EvaluateJavascript(PageGrab.Script, new JsResult(json => RunOnUiThread(() =>
        {
            _grabTab = tab;
            _grabRows = PageGrab.Collect(tab.Media.Snapshot(), json, tab.Title, tab.Url);
            _grabber = new GrabberOverlay(this);
            _grabber.Show();
        })));
    }

    /// <summary>What the grabber page shows (asked for once it has loaded).</summary>
    public object GrabData() => PageGrab.Data(_grabRows, _grabTab is { } t ? (t.Title.Length > 0 ? t.Title : Sites.Short(t.Url)) : "");

    /// <summary>The ticked ones (by their place in the list) are downloaded.</summary>
    public void GrabDownload(IEnumerable<int> picked)
    {
        if (_grabTab is not { } tab) return;
        var items = picked.Where(i => i >= 0 && i < _grabRows.Count).Select(i => _grabRows[i].Item).ToList();
        DownloadGrabbed(tab, items);
    }

    public void GrabClosed()
    {
        _grabber?.Remove();
        _grabber = null;
        _grabRows = [];
    }

    private void DownloadGrabbed(Tab tab, List<GrabbedItem> picked)
    {
        if (picked.Count == 0) return;
        AskNotificationsOnce();
        var engine = tab.Private ? App.PrivateEngine : App.Downloads;
        var referer = tab.Url.StartsWith("http") ? tab.Url : null;
        var agent = tab.View?.Settings.UserAgentString;
        foreach (var item in picked)
        {
            if (item.StreamMedia is { } m && m.Choices.FirstOrDefault(c => !c.AudioOnly) is { } best) { tab.Media.Start(m, best); continue; }
            engine.Add(new DownloadRequest(item.Url, item.FileName, referer, agent, Android.Webkit.CookieManager.Instance?.GetCookie(item.Url)));
        }
        BackgroundDownloads.Kick(this);
        Say(picked.Count == 1 ? $"Downloading {picked[0].FileName}" : $"Downloading {picked.Count} files");
    }

    private sealed class JsResult(Action<string> done) : Java.Lang.Object, Android.Webkit.IValueCallback
    {
        public void OnReceiveValue(Java.Lang.Object? value) => done(value?.ToString() ?? "{}");
    }
}
