using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Vireo.Services;

namespace Vireo.Controls;

/// <summary>
/// The side panel (downloads, history, bookmarks, extensions, import), docked beside the page in the room the window's
/// interface keeps for it. The same card as before: a 56 px header with the title (20, semibold) and a close button, the
/// body under it, a 1 px line on its left; it slides in 48 px and fades (280 ms), and out the same way (200 ms).
/// </summary>
internal sealed class DrawerHost : Island
{
    private readonly Border _card;
    private readonly TranslateTransform _slide = new();
    private readonly TextBlock _title;
    private readonly ContentPresenter _body;

    public DrawerHost(MainWindow owner) : base(owner, owner.PrivateLook)
    {
        Title = "Side panel";
        // Behind the card while it slides: the frame's colour, as the window's own frame was under the old card.
        SetResourceReference(BackgroundProperty, "FrameBrush");

        _title = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var close = new Button { Content = "", HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "Close (Esc)" };
        close.SetResourceReference(StyleProperty, "IconButton");
        close.Click += (_, _) => CloseRequested?.Invoke();
        var head = new Grid { Margin = new Thickness(20, 0, 10, 0) };
        head.Children.Add(_title);
        head.Children.Add(close);

        _body = new ContentPresenter { Margin = new Thickness(0, 0, 0, 6) };
        Grid.SetRow(_body, 1);
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(56) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(head);
        grid.Children.Add(_body);

        _card = new Border { BorderThickness = new Thickness(1, 0, 0, 0), RenderTransform = _slide, Child = grid };
        _card.SetResourceReference(Border.BackgroundProperty, "Surface1");
        _card.SetResourceReference(Border.BorderBrushProperty, "Line");
        Content = new Border { ClipToBounds = true, Child = _card };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.Handled) return;
            e.Handled = true;
            CloseRequested?.Invoke();
        };
    }

    /// <summary>The close button or Esc.</summary>
    public event Action? CloseRequested;

    public new string Title
    {
        get => _title?.Text ?? "";
        private set { if (_title is not null) _title.Text = value; base.Title = value; }
    }

    /// <summary>What the panel shows.</summary>
    public UIElement? Body
    {
        get => _body.Content as UIElement;
        set => _body.Content = value;
    }

    /// <summary>Shows <paramref name="body"/> under <paramref name="title"/> (in place, if it is already open).</summary>
    public void Show(string title, UIElement body)
    {
        Title = title;
        Body = body;
    }

    public void SlideIn() =>
        Motion.Run(_card, _slide, fromX: 48, toX: 0, fromOpacity: 0, toOpacity: 1, Motion.Ms(280), new CubicEase { EasingMode = EasingMode.EaseOut });

    public void SlideOut(Action done) =>
        Motion.Run(_card, _slide, fromX: 0, toX: 48, fromOpacity: 1, toOpacity: 0, Motion.Ms(200), new CubicEase { EasingMode = EasingMode.EaseIn }, done: done);
}
