using System.Windows;
using System.Windows.Media;
using Spectra.Downloads;

namespace Spectra.Controls;

/// <summary>
/// A download's progress as one thin line (the Classic layout's): teal while it runs, quiet while paused, red when it
/// failed. How much is done counts every connection's part together.
/// </summary>
public sealed class SegmentBar : FrameworkElement
{
    private DownloadItem? _item;

    public SegmentBar() => Height = 3;

    public DownloadItem? Item
    {
        get => _item;
        set { _item = value; InvalidateVisual(); }
    }

    public void Refresh() => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        var round = h / 2;
        dc.DrawRoundedRectangle(UiKit.Brush("Surface4"), null, new Rect(0, 0, w, h), round, round);
        var item = _item;
        if (item is null) return;
        double share;
        if (item.State == DownloadState.Completed) share = 1;
        else if (item.Total > 0)
        {
            long done;
            lock (item.Lock) done = item.Segments.Count > 0 ? item.Segments.Sum(s => Math.Max(0, s.Done - s.Start)) : Interlocked.Read(ref item.StreamBytes);
            share = Math.Clamp((double)done / item.Total, 0, 1);
        }
        else return;
        var fill = item.State switch { DownloadState.Paused => UiKit.Brush("Text3"), DownloadState.Failed => UiKit.Brush("Danger"), _ => UiKit.Brush("AccentFill") };
        if (share * w >= 0.5) dc.DrawRoundedRectangle(fill, null, new Rect(0, 0, share * w, h), round, round);
    }
}
