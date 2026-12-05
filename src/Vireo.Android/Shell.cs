using Android.Content;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Views;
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
/// A panel that rises from the bar over a dimmed page (Signal: Surface, 20 dp top corners, no shadow; the dim does the
/// separating). Its rows rise 8 dp and fade in, 16 ms apart. Swipe it down, tap outside it, or go back to close it.
/// </summary>
public sealed class Sheet : IOverlay
{
    private readonly BrowserActivity _owner;
    private readonly FrameLayout _layer;
    private readonly View _dim;
    private readonly LinearLayout _card;
    private readonly LinearLayout _body;
    private bool _closing;
    private float _y0;
    public event Action? Closed;

    public Sheet(BrowserActivity owner)
    {
        _owner = owner;
        var c = owner;
        _layer = new FrameLayout(c) { Clickable = true };
        _dim = new View(c);
        _dim.SetBackgroundColor(Ui.P.Scrim);
        _dim.Alpha = 0;
        _dim.Click += (_, _) => Dismiss();
        _layer.AddView(_dim, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        // The card takes a drag from its rows once it clearly goes down (and the list is at its top), so the whole
        // sheet follows the finger from anywhere on it, not only from the grab line.
        var card = new GestureBar(c) { Orientation = Orientation.Vertical, Clickable = true };
        _card = card;
        _card.SetBackgroundDrawable(Ui.Corners(c, Ui.Surface, 20, 20, 0, 0));
        var grab = new View(c);
        grab.SetBackgroundDrawable(Ui.Round(c, Ui.WithAlpha(Ui.Outline, 0.6f), 2));
        var grabBox = new FrameLayout(c);
        grabBox.SetPadding(0, Ui.Dp(c, 12), 0, Ui.Dp(c, 12));
        grabBox.AddView(grab, new FrameLayout.LayoutParams(Ui.Dp(c, 32), Ui.Dp(c, 4), GravityFlags.CenterHorizontal));
        _card.AddView(grabBox, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        _body = new LinearLayout(c) { Orientation = Orientation.Vertical };
        _body.SetPadding(Ui.Dp(c, 16), 0, Ui.Dp(c, 16), Ui.Dp(c, 12));
        _body.SetClipToPadding(false); // rows run edge to edge (AddFull), over the padding
        var scroll = new ScrollView(c) { VerticalScrollBarEnabled = false, OverScrollMode = OverScrollMode.Never };
        scroll.AddView(_body);
        _card.AddView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        _layer.AddView(_card, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom));
        float ix = 0;
        card.Intercept = ev =>
        {
            if (ev.ActionMasked == MotionEventActions.Down) { _y0 = ev.RawY; ix = ev.RawX; return false; }
            var dy = ev.RawY - _y0;
            return ev.ActionMasked == MotionEventActions.Move && dy > Ui.Dp(c, 10) && dy > Math.Abs(ev.RawX - ix) && scroll.ScrollY == 0;
        };
        DragToClose(grabBox);
        DragToClose(_card);
    }

    public void Add(View v) => _body.AddView(v, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

    /// <summary>A row that runs edge to edge across the sheet (its press reaches the sheet's sides).</summary>
    public void AddFull(View v)
    {
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        lp.SetMargins(-Ui.Dp(_owner, 16), 0, -Ui.Dp(_owner, 16), 0);
        _body.AddView(v, lp);
    }

    public void Show()
    {
        _owner.HideKeyboard();
        _owner.AddOverlay(this, _layer);
        // At most most of the screen; longer content scrolls.
        var max = (int)(_owner.Root.Height * 0.88);
        _card.Measure(View.MeasureSpec.MakeMeasureSpec(_owner.Root.Width, MeasureSpecMode.Exactly), View.MeasureSpec.MakeMeasureSpec(max, MeasureSpecMode.AtMost));
        if (_card.MeasuredHeight >= max) _card.LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, max, GravityFlags.Bottom);
        _card.TranslationY = Math.Max(_card.MeasuredHeight, Ui.Dp(_owner, 300));
        _dim.Animate()!.Alpha(1).SetDuration(Spring.Fade.Ms).SetInterpolator(Spring.Fade).Start();
        _card.Animate()!.TranslationY(0).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
        var rise = Ui.Dp(_owner, 8);
        for (var i = 0; i < _body.ChildCount; i++)
        {
            var child = _body.GetChildAt(i)!;
            child.Alpha = 0;
            child.TranslationY = rise;
            child.Animate()!.Alpha(1).TranslationY(0).SetStartDelay(60 + Math.Min(i, 12) * 16).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
        }
    }

    public void Close() => Dismiss();

    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        _dim.Animate()!.Alpha(0).SetDuration(Spring.Fade.Ms).SetInterpolator(Spring.Fade).Start();
        _card.Animate()!.TranslationY(_card.Height + Ui.Dp(_owner, 8)).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast)
            .WithEndAction(new Java.Lang.Runnable(() => { _owner.RemoveOverlay(this, _layer); Closed?.Invoke(); })).Start();
    }

    /// <summary>A downward drag past a third of the panel (or a quick flick) closes it; otherwise it settles back.</summary>
    private void DragToClose(View handle)
    {
        float lastY = 0; long lastT = 0; var dragging = false; float speed = 0;
        handle.Touch += (_, e) =>
        {
            var ev = e.Event!;
            switch (ev.ActionMasked)
            {
                case MotionEventActions.Down:
                    _y0 = lastY = ev.RawY; lastT = ev.EventTime; dragging = false; speed = 0;
                    e.Handled = handle != _card;
                    return;
                case MotionEventActions.Move:
                    var dy = ev.RawY - _y0;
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
                        else
                        {
                            _card.Animate()!.TranslationY(0).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast).Start();
                            _dim.Animate()!.Alpha(1).SetDuration(Spring.Fade.Ms).Start();
                        }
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

/// <summary>Rows and headings in Signal's measures, shared by every sheet.</summary>
public static class Rows
{
    /// <summary>A section heading inside a sheet: 14/20, semibold, muted.</summary>
    public static TextView Head(Context c, string text)
    {
        var t = Ui.Label(c, text, 14, Ui.Muted, Ui.SemiBold(c), 20);
        t.SetPadding(0, Ui.Dp(c, 16), 0, Ui.Dp(c, 4));
        return t;
    }

    /// <summary>
    /// A row: an icon (muted), the words (16/24) with an optional note under them (14/20; teal when it is live work), and
    /// something at the end. 56 dp high, 72 with a note. Runs edge to edge (16 dp inside).
    /// </summary>
    public static LinearLayout Row(Context c, string? icon, string title, string? note = null, View? end = null, Action? click = null,
        Color? iconColor = null, bool noteLive = false, Color? titleColor = null)
    {
        var row = new LinearLayout(c) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        row.SetMinimumHeight(Ui.Dp(c, note is null ? 56 : 72));
        row.SetPadding(Ui.Dp(c, 16), Ui.Dp(c, 8), Ui.Dp(c, 16), Ui.Dp(c, 8));
        if (icon is not null)
            row.AddView(Ui.IconView(c, icon, iconColor ?? Ui.Muted), new LinearLayout.LayoutParams(Ui.Dp(c, 24), Ui.Dp(c, 24)) { RightMargin = Ui.Dp(c, 16) });
        var texts = new LinearLayout(c) { Orientation = Orientation.Vertical };
        var t = Ui.Label(c, title, 16, titleColor ?? Ui.Text, Ui.Medium(c), 24);
        t.SetMaxLines(2);
        t.Ellipsize = TextUtils.TruncateAt.End;
        texts.AddView(t);
        if (note is not null)
        {
            var n = Ui.Label(c, note, noteLive ? 12 : 14, noteLive ? Ui.SigText : Ui.Muted, noteLive ? Ui.MonoMedium(c) : Ui.Regular(c), noteLive ? 16 : 20);
            n.SetMaxLines(3);
            n.Ellipsize = TextUtils.TruncateAt.End;
            n.SetPadding(0, Ui.Dp(c, 2), 0, 0);
            texts.AddView(n);
        }
        row.AddView(texts, Ui.Fill(1));
        if (end is not null) row.AddView(end, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { LeftMargin = Ui.Dp(c, 8) });
        if (click is not null)
        {
            row.Clickable = true;
            row.SetBackgroundDrawable(Ui.Pressable(c, null, radiusDp: 0));
            row.Click += (_, _) => click();
        }
        return row;
    }

    /// <summary>A quiet button with words (40 dp, Surface-2, 12 dp corners), inside a 48 dp touch area.</summary>
    public static TextView Tonal(Context c, string label, Action click)
    {
        var b = Ui.Label(c, label, 14, Ui.Text, Ui.SemiBold(c));
        b.Gravity = GravityFlags.Center;
        b.SetMinHeight(Ui.Dp(c, 40));
        b.SetPadding(Ui.Dp(c, 16), 0, Ui.Dp(c, 16), 0);
        b.SetBackgroundDrawable(Ui.Pressable(c, Ui.Round(c, Ui.Surface2, 12)));
        b.Clickable = true;
        b.Click += (_, _) => click();
        return b;
    }
}

/// <summary>Message boxes and choices in Vireo's own look (not the phone's stock dialogs).</summary>
public sealed class Dialogs(BrowserActivity owner)
{
    public void Alert(string title, string message, Action done) =>
        Show(title, message, null, [("OK", true, () => done())], () => done());

    public void Confirm(string title, string message, Action<bool> done) =>
        Show(title, message, null, [("Cancel", false, () => done(false)), ("OK", true, () => done(true))], () => done(false));

    public void Confirm(string title, string message, string yes, Action<bool> done) =>
        Show(title, message, null, [("Cancel", false, () => done(false)), (yes, true, () => done(true))], () => done(false));

    /// <summary>Three answers (a site asking for the camera: Block, Once, Allow); the last is the main one.</summary>
    public void Choose3(string title, string message, (string Label, Action Act) a, (string Label, Action Act) b, (string Label, Action Act) c, Action cancelled) =>
        Show(title, message, null, [(a.Label, false, a.Act), (b.Label, false, b.Act), (c.Label, true, c.Act)], cancelled);

    public void Prompt(string title, string message, string value, Action<string?> done)
    {
        var edit = Field(owner, value);
        Show(title, message, edit, [("Cancel", false, () => done(null)), ("OK", true, () => done(edit.Text ?? ""))], () => done(null));
        edit.RequestFocus();
        edit.PostDelayed(() => ((InputMethodManager)owner.GetSystemService(Context.InputMethodService)!).ShowSoftInput(edit, ShowFlags.Implicit), 150);
    }

    /// <summary>A list of choices (a link's long-press menu): a sheet of 56 dp rows.</summary>
    public void Choose(string title, List<(string Label, Action Act)> choices)
    {
        var sheet = new Sheet(owner);
        if (title.Length > 0)
        {
            var head = Ui.Label(owner, title.Length > 90 ? title[..90] + "…" : title, 14, Ui.Muted, Ui.Medium(owner), 20);
            head.SetMaxLines(2);
            head.Ellipsize = TextUtils.TruncateAt.Middle;
            head.SetPadding(0, 0, 0, Ui.Dp(owner, 8));
            sheet.Add(head);
        }
        foreach (var (label, act) in choices)
            sheet.AddFull(Rows.Row(owner, null, label, click: () => { sheet.Dismiss(); act(); }));
        sheet.Show();
    }

    /// <summary>A text box: Surface-2, 48 dp, 12 dp corners, a 2 dp line in the text colour while typing in it.</summary>
    public static EditText Field(Context c, string value)
    {
        var edit = new EditText(c) { Text = value };
        edit.SetSingleLine(true);
        edit.SetTextColor(Ui.Text);
        edit.SetHintTextColor(Ui.Muted);
        edit.Typeface = Ui.Regular(c);
        edit.SetTextSize(Android.Util.ComplexUnitType.Sp, 16);
        edit.SetMinHeight(Ui.Dp(c, 48));
        var idle = Ui.Round(c, Ui.Surface2, 12, Ui.Outline, 1);
        var focused = Ui.Round(c, Ui.Surface2, 12, Ui.Text, 2);
        edit.SetBackgroundDrawable(idle);
        edit.FocusChange += (_, e) => edit.SetBackgroundDrawable(e.HasFocus ? focused : idle);
        edit.SetPadding(Ui.Dp(c, 16), Ui.Dp(c, 12), Ui.Dp(c, 16), Ui.Dp(c, 12));
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) edit.TextCursorDrawable = Ui.Cursor(c);
        edit.SetHighlightColor(Ui.WithAlpha(Ui.Sig, 0.35f));
        return edit;
    }

    private void Show(string title, string message, View? extra, (string Label, bool Primary, Action Act)[] buttons, Action cancelled)
    {
        var box = new ModalBox(owner, cancelled);
        if (title.Length > 0)
        {
            var t = Ui.Label(owner, title, 22, Ui.Text, Ui.SemiBold(owner), 28);
            t.SetPadding(0, 0, 0, Ui.Dp(owner, message.Length > 0 ? 8 : 16));
            box.Body.AddView(t);
        }
        if (message.Length > 0)
        {
            var m = Ui.Label(owner, message, 14, Ui.Muted, Ui.Regular(owner), 20);
            m.SetTextIsSelectable(true);
            m.SetPadding(0, 0, 0, Ui.Dp(owner, 20));
            box.Body.AddView(m);
        }
        if (extra is not null) box.Body.AddView(extra, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Ui.Dp(owner, 20) });
        var row = new LinearLayout(owner) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.End | GravityFlags.CenterVertical);
        foreach (var (label, primary, act) in buttons)
        {
            var b = Button(owner, label, primary);
            b.Click += (_, _) => { box.CloseWith(act); };
            row.AddView(b, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Ui.Dp(owner, 48)) { LeftMargin = Ui.Dp(owner, 8) });
        }
        box.Body.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        box.Show();
    }

    /// <summary>
    /// A button with words: the main choice is filled in the text colour (teal is kept for Vireo's live work); the other is
    /// plain words. 48 dp to touch, 12 dp corners.
    /// </summary>
    public static TextView Button(Context c, string label, bool primary)
    {
        var b = Ui.Label(c, label, 15, primary ? Ui.Bg : Ui.Text, Ui.SemiBold(c));
        b.Gravity = GravityFlags.Center;
        b.SetMinWidth(Ui.Dp(c, 72));
        b.SetMinHeight(Ui.Dp(c, 48));
        b.SetPadding(Ui.Dp(c, 20), 0, Ui.Dp(c, 20), 0);
        b.SetBackgroundDrawable(Ui.Pressable(c, primary ? Ui.Round(c, Ui.Text, 12) : null));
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
            _layer.SetBackgroundColor(Ui.P.Scrim);
            _layer.Click += (_, _) => Close();
            _card = new LinearLayout(owner) { Orientation = Orientation.Vertical, Clickable = true };
            _card.SetBackgroundDrawable(Ui.Round(owner, Ui.Surface, 20));
            _card.SetPadding(Ui.Dp(owner, 24), Ui.Dp(owner, 24), Ui.Dp(owner, 16), Ui.Dp(owner, 12));
            var lp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Center);
            lp.SetMargins(Ui.Dp(owner, 24), 0, Ui.Dp(owner, 24), 0);
            _layer.AddView(_card, lp);
        }

        public void Show()
        {
            _owner.AddOverlay(this, _layer);
            _layer.Alpha = 0;
            _card.TranslationY = Ui.Dp(_owner, 8);
            _layer.Animate()!.Alpha(1).SetDuration(Spring.Fade.Ms).SetInterpolator(Spring.Fade).Start();
            _card.Animate()!.TranslationY(0).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
        }

        public void Close() => CloseWith(_cancelled);

        public void CloseWith(Action then)
        {
            if (_done) return;
            _done = true;
            _owner.HideKeyboard();
            _layer.Animate()!.Alpha(0).SetDuration(Spring.Fade.Ms).WithEndAction(new Java.Lang.Runnable(() => _owner.RemoveOverlay(this, _layer))).Start();
            then();
        }
    }
}

/// <summary>A short notice above the bar ("Saved 248 MB · Open"): inverse (the text colour as its background), 56 dp.</summary>
public sealed class Snack(BrowserActivity owner)
{
    private LinearLayout? _box;
    private TextView? _text, _action;
    private Action? _act;
    private readonly Android.OS.Handler _later = new(Android.OS.Looper.MainLooper!);
    private Java.Lang.Runnable? _hide;
    private Palette? _paintedFor;

    public void Show(string text, string? action = null, Action? act = null, int ms = 3200)
    {
        if (_box is null) Build();
        if (_paintedFor != Ui.P) Paint();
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
            box.TranslationY = Ui.Dp(owner, 8);
            box.Animate()!.Alpha(1).TranslationY(0).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
        }
        if (_hide is not null) _later.RemoveCallbacks(_hide);
        _hide = new Java.Lang.Runnable(Hide);
        _later.PostDelayed(_hide, ms);
    }

    public void Hide()
    {
        if (_box is not { Visibility: ViewStates.Visible } box) return;
        box.Animate()!.Alpha(0).TranslationY(Ui.Dp(owner, 8)).SetDuration(Spring.Fade.Ms).WithEndAction(new Java.Lang.Runnable(() => box.Visibility = ViewStates.Gone)).Start();
    }

    /// <summary>Where it sits: just above the bar (or the hub's sections), 8 dp from the sides.</summary>
    public void Lift(int bottomPx)
    {
        if (_box?.LayoutParameters is FrameLayout.LayoutParams lp && lp.BottomMargin != bottomPx) { lp.BottomMargin = bottomPx; _box.LayoutParameters = lp; }
    }

    private void Paint()
    {
        _paintedFor = Ui.P;
        _box!.SetBackgroundDrawable(Ui.Round(owner, Ui.Text, 12));
        _text!.SetTextColor(Ui.Bg);
        _action!.SetTextColor(Ui.P.ToastAction);
    }

    private void Build()
    {
        var c = owner;
        _box = new LinearLayout(c) { Orientation = Orientation.Horizontal, Visibility = ViewStates.Gone };
        _box.SetGravity(GravityFlags.CenterVertical);
        _box.SetMinimumHeight(Ui.Dp(c, 56));
        _box.SetPadding(Ui.Dp(c, 16), 0, Ui.Dp(c, 4), 0);
        _text = Ui.Label(c, "", 15, Ui.Bg, Ui.Medium(c), 20);
        _text.SetMaxLines(2);
        _text.Ellipsize = TextUtils.TruncateAt.Middle;
        _text.SetPadding(0, Ui.Dp(c, 8), 0, Ui.Dp(c, 8));
        _box.AddView(_text, Ui.Fill(1));
        _action = Ui.Label(c, "", 15, Ui.P.ToastAction, Ui.SemiBold(c));
        _action.Gravity = GravityFlags.Center;
        _action.SetMinHeight(Ui.Dp(c, 48));
        _action.SetPadding(Ui.Dp(c, 14), 0, Ui.Dp(c, 14), 0);
        _action.SetBackgroundDrawable(Ui.Pressable(c, null));
        _action.Clickable = true;
        _action.Click += (_, _) => { Hide(); _act?.Invoke(); };
        _box.AddView(_action);
        var lp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom);
        lp.SetMargins(Ui.Dp(c, 8), 0, Ui.Dp(c, 8), Ui.Dp(c, 72));
        owner.Root.AddView(_box, lp);
        Paint();
    }
}
