using System.Windows;

namespace Vireo.Controls;

/// <summary>
/// A part of the browser window that Vireo still draws itself over the page's place (the Settings page, the grid of all
/// tabs): a window of its own kept exactly over the page area, until it moves into the window's interface.
/// </summary>
internal sealed class PageHost : Island
{
    public PageHost(MainWindow owner) : base(owner, owner.PrivateLook)
    {
        Title = owner.Title;
        owner.PageAreaChanged += () => Place = owner.PageAreaPixels;
        Place = owner.PageAreaPixels;
    }

    /// <summary>What it shows.</summary>
    public UIElement? Child
    {
        get => Content as UIElement;
        set => Content = value;
    }
}
