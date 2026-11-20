using Android.Animation;
using Android.Content;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Views;
using Android.Views.Animations;
using Android.Views.InputMethods;
using Android.Widget;
using Color = Android.Graphics.Color;

namespace Vireo.Mobile;

/// <summary>Something laid over the browser (a sheet, a message box) that the back gesture closes first.</summary>
public interface IOverlay
{
    void Close();
}

/// <summary>
/// A panel that slides up from the bottom over a dimmed page, drawn in Vireo's own window (so it animates smoothly and
/// the back gesture closes it). Swipe it down, tap outside it, or go back to close it.
/// </summary>
public sealed class Sheet : IOverlay
{
    private readonly BrowserActivity _owner;
    private readonly FrameLayout _layer;
    private readonly View _dim;
    private readonly LinearLayout _card;
    private readonly LinearLayout _body;
    private bool _closing;
    public event Action? Closed;

    public Sheet(BrowserActivity owner)
    {
        _owner = owner;
        var c = owner;
        _layer = new FrameLayout(c) { Clickable = true };
        _dim = new View(c);
        _dim.SetBackgroundColor(Color.ParseColor("#A6000000"));
        _dim.Alpha = 0;
        _dim.Click += (_, _) => Dismiss();
        _layer.AddView(_dim, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        _card = new LinearLayout(c) { Orientation = Orientation.Vertical, Clickable = true, Elevation = Ui.Dp(c, 16) };
        var shape = new GradientDrawable();
        shape.SetColor(Color.ParseColor("#16211F"));
        var r = Ui.Dp(c, 28);
        shape.SetCornerRadii([r, r, r, r, 0, 0, 0, 0]);
        shape.SetStroke(1, Color.ParseColor("#1FFFFFFF"));
        _card.Background = shape;
        var grab = new View(c);
        grab.SetBackgroundDrawable(Ui.Round(c, Color.ParseColor("#4A5C58"), 2));
        var grabBox = new FrameLayout(c);
        grabBox.SetPadding(0, Ui.Dp(c, 10), 0, Ui.Dp(c, 10));
        grabBox.AddView(grab, new FrameLayout.LayoutParams(Ui.Dp(c, 40), Ui.Dp(c, 4), GravityFlags.CenterHorizontal));
        _card.AddView(grabBox, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        _body = new LinearLayout(c) { Orientation = Orientation.Vertical };
        _body.SetPadding(Ui.Dp(c, 16), 0, Ui.Dp(c, 16), Ui.Dp(c, 20));
        var scroll = new ScrollView(c) { VerticalScrollBarEnabled = false, OverScrollMode = OverScrollMode.Never };
        scroll.AddView(_body);
        _card.AddView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        var cardParams = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom);
        _layer.AddView(_card, cardParams);
        DragToClose(grabBox);
        DragToClose(_card);
    }

    public void Add(View v) => _body.AddView(v, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

    public void Show()
    {
        _owner.HideKeyboard();
        _owner.AddOverlay(this, _layer);
        // At most most of the screen; longer content scrolls.
        var max = (int)(_owner.Root.Height * 0.86);
        _card.Measure(View.MeasureSpec.MakeMeasureSpec(_owner.Root.Width, MeasureSpecMode.Exactly), View.MeasureSpec.MakeMeasureSpec(max, MeasureSpecMode.AtMost));
        if (_card.MeasuredHeight >= max) _card.LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, max, GravityFlags.Bottom);
        _card.TranslationY = Math.Max(_card.MeasuredHeight, Ui.Dp(_owner, 300));
        _dim.Animate()!.Alpha(1).SetDuration(200).Start();
        _card.Animate()!.TranslationY(0).SetDuration(280).SetInterpolator(new DecelerateInterpolator(2.2f)).Start();
    }

    public void Close() => Dismiss();

    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        _dim.Animate()!.Alpha(0).SetDuration(180).Start();
        _card.Animate()!.TranslationY(_card.Height + Ui.Dp(_owner, 20)).SetDuration(200).SetInterpolator(new AccelerateInterpolator(1.6f))
            .WithEndAction(new Java.Lang.Runnable(() => { _owner.RemoveOverlay(this, _layer); Closed?.Invoke(); })).Start();
    }

    /// <summary>A downward drag past a third of the panel (or a quick flick) closes it; otherwise it springs back.</summary>
    private void DragToClose(View handle)
    {
        float startY = 0, lastY = 0; long lastT = 0; var dragging = false; float speed = 0;
        handle.Touch += (_, e) =>
        {
            var ev = e.Event!;
            switch (ev.ActionMasked)
            {
                case MotionEventActions.Down:
                    startY = lastY = ev.RawY; lastT = ev.EventTime; dragging = false; speed = 0;
                    e.Handled = handle == _card ? false : true;
                    return;
                case MotionEventActions.Move:
                    var dy = ev.RawY - startY;
                    if (!dragging && dy > Ui.Dp(_owner, 8)) dragging = true;
                    if (dragging)
                    {
                        _card.TranslationY = Math.Max(0, dy);
                        _dim.Alpha = Math.Clamp(1 - dy / Math.Max(1, _card.Height), 0, 1);
                        if (ev.EventTime > lastT) speed = (ev.RawY - lastY) / (ev.EventTime - lastT);
                        lastY = ev.RawY; lastT = ev.EventTime;
                    }
                    e.Handled = dragging;
                    return;
                case MotionEventActions.Up or MotionEventActions.Cancel:
                    if (dragging)
                    {
                        if (_card.TranslationY > _card.Height / 3f || speed > 1.2f) Dismiss();
                        else { _card.Animate()!.TranslationY(0).SetDuration(180).SetInterpolator(new DecelerateInterpolator()).Start(); _dim.Animate()!.Alpha(1).SetDuration(180).Start(); }
                        e.Handled = true;
                        return;
                    }
                    e.Handled = false;
                    return;
            }
            e.Handled = false;
        };
    }
}

/// <summary>Message boxes and choices in Vireo's own look (not the phone's stock dialogs).</summary>
public sealed class Dialogs(BrowserActivity owner)
{
    public void Alert(string title, string message, Action done) =>
        Show(title, message, null, [("OK", true, () => done())], () => done());

    public void Confirm(string title, string message, Action<bool> done) =>
        Show(title, message, null, [("Cancel", false, () => done(false)), ("OK", true, () => done(true))], () => done(false));

    public void Prompt(string title, string message, string value, Action<string?> done)
    {
        var edit = Field(owner, value);
        Show(title, message, edit, [("Cancel", false, () => done(null)), ("OK", true, () => done(edit.Text ?? ""))], () => done(null));
        edit.RequestFocus();
        edit.PostDelayed(() => ((InputMethodManager)owner.GetSystemService(Context.InputMethodService)!).ShowSoftInput(edit, ShowFlags.Implicit), 150);
    }

    /// <summary>A list of choices (a link's long-press menu): a sheet of rows.</summary>
    public void Choose(string title, List<(string Label, Action Act)> choices)
    {
        var sheet = new Sheet(owner);
        var head = Ui.Label(owner, title.Length > 90 ? title[..90] + "…" : title, 12.5f, Ui.Muted, Ui.Medium(owner));
        head.SetMaxLines(2);
        head.Ellipsize = TextUtils.TruncateAt.Middle;
        head.SetPadding(Ui.Dp(owner, 6), 0, Ui.Dp(owner, 6), Ui.Dp(owner, 8));
        sheet.Add(head);
        foreach (var (label, act) in choices)
        {
            var row = Ui.Label(owner, label, 15.5f, Ui.Text, Ui.Medium(owner));
            row.SetPadding(Ui.Dp(owner, 6), Ui.Dp(owner, 14), Ui.Dp(owner, 6), Ui.Dp(owner, 14));
            row.Clickable = true;
            row.SetBackgroundDrawable(Ui.Pressable(owner, Ui.Round(owner, Color.Transparent, 12)));
            row.Click += (_, _) => { sheet.Dismiss(); act(); };
            sheet.Add(row);
        }
        sheet.Show();
    }

    public static EditText Field(Context c, string value)
    {
        var edit = new EditText(c) { Text = value };
        edit.SetSingleLine(true);
        edit.SetTextColor(Ui.Text);
        edit.SetHintTextColor(Ui.Muted);
        edit.Typeface = Ui.Medium(c);
        edit.SetTextSize(Android.Util.ComplexUnitType.Sp, 15);
        edit.SetBackgroundDrawable(Ui.Round(c, Ui.Bg, 14, Ui.AccentLine));
        edit.SetPadding(Ui.Dp(c, 14), Ui.Dp(c, 12), Ui.Dp(c, 14), Ui.Dp(c, 12));
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) edit.TextCursorDrawable = Ui.Round(c, Ui.Accent, 1);
        return edit;
    }

    private void Show(string title, string message, View? extra, (string Label, bool Primary, Action Act)[] buttons, Action cancelled)
    {
        var box = new ModalBox(owner, cancelled);
        if (title.Length > 0)
        {
            var t = Ui.Label(owner, title, 18, Ui.Text, Ui.Bold(owner));
            t.SetPadding(0, 0, 0, Ui.Dp(owner, message.Length > 0 ? 8 : 16));
            box.Body.AddView(t);
        }
        if (message.Length > 0)
        {
            var m = Ui.Label(owner, message, 14.5f, Color.ParseColor("#B6C6C2"));
            m.SetLineSpacing(Ui.Dp(owner, 3), 1);
            m.SetTextIsSelectable(true);
            m.SetPadding(0, 0, 0, Ui.Dp(owner, 18));
            box.Body.AddView(m);
        }
        if (extra is not null) box.Body.AddView(extra, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Ui.Dp(owner, 18) });
        var row = new LinearLayout(owner) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.End);
        foreach (var (label, primary, act) in buttons)
        {
            var b = Button(owner, label, primary);
            b.Click += (_, _) => { box.CloseWith(act); };
            row.AddView(b, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { LeftMargin = Ui.Dp(owner, 8) });
        }
        box.Body.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        box.Show();
    }

    /// <summary>A pill button: teal for the main choice, quiet for the other.</summary>
    public static TextView Button(Context c, string label, bool primary)
    {
        var b = Ui.Label(c, label, 14.5f, primary ? Ui.AccentInk : Ui.Text, Ui.Bold(c));
        b.Gravity = GravityFlags.Center;
        b.SetMinWidth(Ui.Dp(c, 84));
        b.SetPadding(Ui.Dp(c, 18), Ui.Dp(c, 12), Ui.Dp(c, 18), Ui.Dp(c, 12));
        b.SetBackgroundDrawable(Ui.Pressable(c, Ui.Round(c, primary ? Ui.Accent : Ui.Card2, 14)));
        b.Clickable = true;
        return b;
    }

    /// <summary>A card in the middle of the screen over a dimmed page; back (or a tap outside) cancels it.</summary>
    private sealed class ModalBox : IOverlay
    {
        private readonly BrowserActivity _owner;
        private readonly FrameLayout _layer;
        private readonly LinearLayout _card;
        private readonly Action _cancelled;
        private bool _done;
        public LinearLayout Body => _card;

        public ModalBox(BrowserActivity owner, Action cancelled)
        {
            _owner = owner;
            _cancelled = cancelled;
            _layer = new FrameLayout(owner) { Clickable = true };
            _layer.SetBackgroundColor(Color.ParseColor("#A6000000"));
            _layer.Click += (_, _) => Close();
            _card = new LinearLayout(owner) { Orientation = Orientation.Vertical, Clickable = true, Elevation = Ui.Dp(owner, 18) };
            _card.SetBackgroundDrawable(Ui.Round(owner, Color.ParseColor("#18231F"), 24, Color.ParseColor("#22FFFFFF")));
            _card.SetPadding(Ui.Dp(owner, 22), Ui.Dp(owner, 22), Ui.Dp(owner, 18), Ui.Dp(owner, 16));
            var lp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Center);
            lp.SetMargins(Ui.Dp(owner, 24), 0, Ui.Dp(owner, 24), 0);
            _layer.AddView(_card, lp);
        }

        public void Show()
        {
            _owner.AddOverlay(this, _layer);
            _layer.Alpha = 0;
            _card.ScaleX = _card.ScaleY = 0.94f;
            _layer.Animate()!.Alpha(1).SetDuration(160).Start();
            _card.Animate()!.ScaleX(1).ScaleY(1).SetDuration(220).SetInterpolator(new DecelerateInterpolator(2f)).Start();
        }

        public void Close() => CloseWith(_cancelled);

        public void CloseWith(Action then)
        {
            if (_done) return;
            _done = true;
            _owner.HideKeyboard();
            _layer.Animate()!.Alpha(0).SetDuration(140).WithEndAction(new Java.Lang.Runnable(() => _owner.RemoveOverlay(this, _layer))).Start();
            then();
        }
    }
}

/// <summary>A short notice above the bar ("Downloading video.mp4 · View"), in place of the phone's toasts.</summary>
public sealed class Snack(BrowserActivity owner)
{
    private LinearLayout? _box;
    private TextView? _text, _action;
    private Action? _act;
    private readonly Android.OS.Handler _later = new(Android.OS.Looper.MainLooper!);
    private Java.Lang.Runnable? _hide;

    public void Show(string text, string? action = null, Action? act = null, int ms = 3200)
    {
        if (_box is null) Build();
        _text!.Text = text;
        _act = act;
        _action!.Text = action ?? "";
        _action.Visibility = action is null ? ViewStates.Gone : ViewStates.Visible;
        var box = _box!;
        box.BringToFront(); // over the tab screen and the hub too
        if (box.Visibility != ViewStates.Visible)
        {
            box.Visibility = ViewStates.Visible;
            box.Alpha = 0;
            box.TranslationY = Ui.Dp(owner, 24);
            box.Animate()!.Alpha(1).TranslationY(0).SetDuration(220).SetInterpolator(new DecelerateInterpolator(2f)).Start();
        }
        if (_hide is not null) _later.RemoveCallbacks(_hide);
        _hide = new Java.Lang.Runnable(Hide);
        _later.PostDelayed(_hide, ms);
    }

    public void Hide()
    {
        if (_box is not { Visibility: ViewStates.Visible } box) return;
        box.Animate()!.Alpha(0).TranslationY(Ui.Dp(owner, 16)).SetDuration(180).WithEndAction(new Java.Lang.Runnable(() => box.Visibility = ViewStates.Gone)).Start();
    }

    private void Build()
    {
        var c = owner;
        _box = new LinearLayout(c) { Orientation = Orientation.Horizontal, Visibility = ViewStates.Gone, Elevation = Ui.Dp(c, 10) };
        _box.SetGravity(GravityFlags.CenterVertical);
        _box.SetBackgroundDrawable(Ui.Round(c, Color.ParseColor("#22312D"), 16, Color.ParseColor("#4D3DDBB9")));
        _box.SetPadding(Ui.Dp(c, 16), Ui.Dp(c, 6), Ui.Dp(c, 6), Ui.Dp(c, 6));
        _text = Ui.Label(c, "", 14, Ui.Text, Ui.Medium(c));
        _text.SetMaxLines(2);
        _text.Ellipsize = TextUtils.TruncateAt.Middle;
        _text.SetPadding(0, Ui.Dp(c, 9), 0, Ui.Dp(c, 9));
        _box.AddView(_text, Ui.Fill(1));
        _action = Ui.Label(c, "", 14, Ui.Accent, Ui.Bold(c));
        _action.SetPadding(Ui.Dp(c, 14), Ui.Dp(c, 10), Ui.Dp(c, 12), Ui.Dp(c, 10));
        _action.SetBackgroundDrawable(Ui.Pressable(c, Ui.Round(c, Color.Transparent, 12)));
        _action.Clickable = true;
        _action.Click += (_, _) => { Hide(); _act?.Invoke(); };
        _box.AddView(_action);
        var lp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom);
        lp.SetMargins(Ui.Dp(c, 12), 0, Ui.Dp(c, 12), Ui.Dp(c, 76));
        owner.Root.AddView(_box, lp);
    }
}
