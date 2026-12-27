using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using StepRecorder.Core;
using Geometry = StepRecorder.Core.Geometry;

namespace StepRecorder.App;

/// <summary>シークバーの目印。Number が 0 ならステップではなく、番号を出さず、吸い付かない。</summary>
public sealed record SeekMarker(double Time, int Number, string Screen, string Text, Color Color);

/// <summary>動画のコマを並べた帯のシークバー。値は秒。使う区間(SelectionStart〜SelectionEnd)は両端をつかんで動かせる。</summary>
public sealed class SeekBar : Slider
{
    internal const double Inset = 12; // 両端の、時刻に当てない幅。App.xaml のつまみの幅の半分
    const double HandleWidth = 9, SnapDistance = 5, NearDistance = 8;
    internal const double BandTop = 19, BandHeight = 45; // コマの帯。上は現在位置の時刻の場所

    enum Drag { None, Seek, Start, End }

    static readonly Brush AccentBrush = Fill(Color.FromRgb(0x25, 0x63, 0xEB)), InkBrush = Fill(Color.FromRgb(0x1F, 0x29, 0x37)), RailBrush = Fill(Color.FromRgb(0xD3, 0xD8, 0xE0)), RangeBrush = Fill(Color.FromRgb(0xF5, 0x9E, 0x0B)),
        Veil = Fill(Color.FromArgb(0xB4, 0xFA, 0xFA, 0xFA)), Ghost = Fill(Color.FromArgb(0x80, 0x1F, 0x29, 0x37)), CellEdge = Fill(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF));

    IReadOnlyList<SeekMarker> markers = [];
    int selectedMarker;

    FrameStrip? frames;
    readonly List<FrameStrip> oldFrames = [];
    double aspect = 16.0 / 9;
    ScrollViewer? scroller;

    Drag drag;
    double grab; // つかんだ所と端のずれ
    (double Start, double End) before;
    double? hover; // マウスの X。離れていれば null

    readonly Popup bubble;
    readonly Image bubbleImage = new() { Stretch = Stretch.Uniform, Margin = new(0, 0, 0, 5) };
    readonly TextBlock bubbleTime = new() { FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock bubbleText = new() { TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center };

    /// <summary>使う区間の端を動かし終えた。動かさなかった方は null。</summary>
    public event Action<double?, double?>? RangeChanged;

    /// <summary>区間はこれより短くできない(秒)。</summary>
    public double MinRange { get; set; } = 0.1;

    public SeekBar()
    {
        Height = 68;
        FocusVisualStyle = null; // 現在位置の時刻の色で示す
        var text = new StackPanel { MaxWidth = 240 };
        foreach (var e in new UIElement[] { bubbleImage, bubbleTime, bubbleText }) text.Children.Add(e);
        foreach (var t in new[] { bubbleTime, bubbleText }) t.Foreground = Brushes.White;
        bubble = new Popup
        {
            AllowsTransparency = true, IsHitTestVisible = false, Placement = PlacementMode.Relative, PlacementTarget = this,
            Child = new Border { Background = Fill(Color.FromArgb(0xF0, 0x1F, 0x29, 0x37)), CornerRadius = new(6), Padding = new(6, 5, 6, 5), Child = text },
        };
        Loaded += (_, _) => Follow(FindScroller());
        Unloaded += (_, _) => Follow(null);
        IsVisibleChanged += (_, _) => { if (!IsVisible) HideBubble(); };
    }

    /// <summary>目印(時刻順にして持つ)。</summary>
    public IReadOnlyList<SeekMarker> Markers
    {
        get => markers;
        set { markers = [.. value.OrderBy(m => m.Time)]; InvalidateVisual(); }
    }

    /// <summary>選んでいる目印の番号。大きく描く。</summary>
    public int SelectedMarker
    {
        get => selectedMarker;
        set { selectedMarker = value; InvalidateVisual(); }
    }

    /// <summary>コマを取り出す動画。</summary>
    public void SetVideo(string path, int width, int height)
    {
        if (width > 0 && height > 0) aspect = Math.Clamp((double)width / height, 0.3, 4);
        if (frames?.Video == path) return;
        if (frames != null) { frames.Stop(wait: false); oldFrames.Add(frames); }
        oldFrames.RemoveAll(f => !f.Running);
        bubbleImage.Source = null;
        frames = new FrameStrip(path);
        frames.Loaded += () => { InvalidateVisual(); ShowBubbleFrame(); };
        InvalidateVisual();
    }

    /// <summary>動画のファイルを閉じる。</summary>
    public void CloseVideo()
    {
        HideBubble();
        foreach (var f in oldFrames.Append(frames)) f?.Dispose();
        oldFrames.Clear();
        frames = null;
    }

    // ---- 時刻と位置 ----

    double Span => Math.Max(Maximum - Minimum, 1e-6);
    double SecondsPerPixel => Span / Math.Max(1, ActualWidth - 2 * Inset);
    internal double X(double time) => Geometry.TrackX((time - Minimum) / Span, Math.Max(ActualWidth, 2 * Inset + 1), Inset);
    double TimeAt(double x) => Math.Clamp(Minimum + (x - Inset) * SecondsPerPixel, Minimum, Maximum);
    double Snapped(double x) =>
        Math.Clamp(SeekBarMath.Snap(TimeAt(x), markers.Where(m => m.Number > 0).Select(m => m.Time), SnapDistance * SecondsPerPixel), Minimum, Maximum);

    /// <summary>見えている範囲(拡大するととても広くなるので、描くのはここだけにする)。</summary>
    (double Left, double Right) Seen()
    {
        if (scroller is not { ViewportWidth: > 0 } || !scroller.IsAncestorOf(this)) return (0, ActualWidth);
        var left = scroller.TranslatePoint(new(), this).X;
        return (Math.Max(0, left - 4), Math.Min(ActualWidth, left + scroller.ViewportWidth + 4));
    }

    ScrollViewer? FindScroller()
    {
        for (var p = VisualTreeHelper.GetParent(this); p != null; p = VisualTreeHelper.GetParent(p))
            if (p is ScrollViewer s) return s;
        return null;
    }

    void Follow(ScrollViewer? s)
    {
        if (scroller != null) scroller.ScrollChanged -= Scrolled;
        scroller = s;
        if (scroller != null) scroller.ScrollChanged += Scrolled;
    }

    void Scrolled(object sender, ScrollChangedEventArgs e) => InvalidateVisual();

    // ---- マウス ----

    (Rect Start, Rect End)? Handles()
    {
        if (!IsSelectionRangeEnabled) return null;
        return (new(X(SelectionStart) - HandleWidth, BandTop - 3, HandleWidth, BandHeight + 6), new(X(SelectionEnd), BandTop - 3, HandleWidth, BandHeight + 6));
    }

    Drag HandleAt(Point p)
    {
        if (Handles() is not var (start, end)) return Drag.None;
        start.Inflate(2, 3);
        end.Inflate(2, 3);
        start.Width -= 2; // 内側(動画の上)は広げない
        end = new(end.X + 2, end.Y, end.Width - 2, end.Height);
        return start.Contains(p) ? Drag.Start : end.Contains(p) ? Drag.End : Drag.None;
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!CaptureMouse()) return;
        Press(e.GetPosition(this));
    }

    internal void Press(Point p)
    {
        before = (SelectionStart, SelectionEnd);
        var over = HandleAt(p);
        drag = over != Drag.None ? over : Drag.Seek;
        grab = drag switch { Drag.Start => p.X - X(SelectionStart), Drag.End => p.X - X(SelectionEnd), _ => 0 };
        if (drag == Drag.Seek) Value = Snapped(p.X);
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        MoveTo(e.GetPosition(this));
    }

    internal void MoveTo(Point p)
    {
        if (drag == Drag.Seek) Value = Snapped(p.X);
        else if (drag is Drag.Start or Drag.End) DragRange(p.X - grab);
        Cursor = drag is Drag.Start or Drag.End || drag == Drag.None && HandleAt(p) != Drag.None ? Cursors.SizeWE : null;
        hover = p.X;
        ShowBubble();
        InvalidateVisual();
    }

    void DragRange(double x)
    {
        var t = Snapped(x);
        if (!markers.Any(m => m.Number > 0 && m.Time == t)) t = Math.Round(t, 3); // 端数で 0.1 秒小さく表示されないようにする。目印の時刻は、前後が入れ替わらないようそのまま使う
        var original = drag == Drag.Start ? before.Start : before.End;
        t = drag == Drag.Start ? Math.Max(Minimum, Math.Min(t, before.End - MinRange)) : Math.Min(Maximum, Math.Max(t, before.Start + MinRange));
        if (Math.Abs(x - X(original)) < 1 || Math.Abs(t - original) < 0.001) t = original; // 元の所に戻したら、変えていないことにする
        if (drag == Drag.Start) SelectionStart = t;
        else SelectionEnd = t;
        Value = t;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (drag == Drag.None) return;
        e.Handled = true;
        Release();
    }

    internal void Release()
    {
        var (done, range) = (drag, (Start: SelectionStart, End: SelectionEnd));
        drag = Drag.None; // 先に終えておき、マウスを放したときに区間を戻さない
        ReleaseMouseCapture();
        if (done == Drag.Start && range.Start != before.Start) RangeChanged?.Invoke(range.Start, null);
        else if (done == Drag.End && range.End != before.End) RangeChanged?.Invoke(null, range.End);
        RaiseEvent(new DragCompletedEventArgs(0, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
        InvalidateVisual();
    }

    /// <summary>ほかにマウスを取られたら、区間は動かす前に戻す。</summary>
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (drag is Drag.Start or Drag.End) (SelectionStart, SelectionEnd) = before;
        drag = Drag.None;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        HideBubble();
    }

    // ---- 吹き出し ----

    SeekMarker? NearMarker(double x) =>
        markers.Where(m => Math.Abs(X(m.Time) - x) <= NearDistance).MinBy(m => Math.Abs(X(m.Time) - x));

    internal void HideBubble()
    {
        hover = null;
        bubble.IsOpen = false;
        InvalidateVisual();
    }

    TimeSpan BubbleFrameTime()
    {
        var q = Math.Max(0.1, SecondsPerPixel * 2); // 少し動かすたびに取り出し直さない
        return TimeSpan.FromSeconds(Math.Round(TimeAt(hover ?? 0) / q) * q);
    }

    internal string BubbleTime => bubbleTime.Text;

    void ShowBubble()
    {
        if (hover is not { } x) return;
        var moving = drag != Drag.None;
        if (moving) x = X(Value); // 吸い付きや区間の限界も入れた、実際に決まる時刻を出す
        var time = moving ? Value : TimeAt(x);
        bubbleTime.Text = TimeText.Position(TimeSpan.FromSeconds(time));
        var text = NearMarker(x) is { } near ? string.Join("\n", new[] { near.Number > 0 ? $"{near.Number}. {near.Screen}" : near.Screen, near.Text }.Where(s => s != "")) : "";
        bubbleText.Text = text;
        bubbleText.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
        ShowBubbleFrame();
        var child = (UIElement)bubble.Child;
        child.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        bubble.HorizontalOffset = x - child.DesiredSize.Width / 2;
        bubble.VerticalOffset = -child.DesiredSize.Height - 4;
        bubble.IsOpen = true;
    }

    /// <summary>吹き出しにコマを出す。動かしている間は表示欄に出るので出さない。</summary>
    void ShowBubbleFrame()
    {
        if (hover == null) return;
        var show = drag == Drag.None && frames != null;
        bubbleImage.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        (bubbleImage.Width, bubbleImage.Height) = aspect >= 16.0 / 9 ? (208.0, 208 / aspect) : (117 * aspect, 117.0); // 読めるまでも場所を取り、吹き出しが動かないようにする
        var at = BubbleFrameTime();
        if ((frames!.Exact(at) ?? frames.Nearest(at)) is { } image) bubbleImage.Source = image;
        RequestFrames();
    }

    // ---- 描く ----

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ValueProperty || e.Property == MinimumProperty || e.Property == MaximumProperty || e.Property == SelectionStartProperty
            || e.Property == SelectionEndProperty || e.Property == IsSelectionRangeEnabledProperty || e.Property == IsKeyboardFocusedProperty) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new(RenderSize)); // どこを押しても受け取る
        if (ActualWidth <= 2 * Inset) return;
        var (left, right) = Seen();
        var (from, to, head) = (X(Minimum), X(Maximum), X(Value));
        DrawFilm(dc, left, right, from, to);
        if (IsSelectionRangeEnabled) DrawRange(dc, from, to);
        DrawMarkers(dc, left, right);
        if (hover is { } x && drag == Drag.None && x >= from && x <= to) dc.DrawRectangle(Ghost, null, new(x - 0.5, BandTop - 2, 1, BandHeight + 4));
        DrawHead(dc, left, right, head);
        DrawHandles(dc); // 区間の頭にいるつまみに隠れないよう、最後に描く
    }

    double CellWidth => Math.Max(24, BandHeight * aspect);

    TimeSpan CellTime(int i, double cell)
    {
        var seconds = cell * SecondsPerPixel;
        var q = Math.Pow(2, Math.Floor(Math.Log2(Math.Max(seconds / 4, 1.0 / 32)))); // 拡大縮小しても同じ時刻のコマを使い回せるように丸める
        return TimeSpan.FromSeconds(Math.Round(TimeAt(Inset + (i + 0.5) * cell) / q) * q);
    }

    (int First, int Last) Cells(double left, double right, double cell) =>
        (Math.Max(0, (int)((left - Inset) / cell)), (int)Math.Min((right - Inset) / cell, (ActualWidth - 2 * Inset - 0.5) / cell));

    void RequestFrames()
    {
        if (frames == null) return;
        var want = new List<TimeSpan>();
        if (hover != null && drag == Drag.None) want.Add(BubbleFrameTime());
        var (left, right) = Seen();
        var cell = CellWidth;
        var (first, last) = Cells(left, right, cell);
        for (var i = first; i <= last; i++) want.Add(CellTime(i, cell));
        frames.Want(want);
    }

    void DrawFilm(DrawingContext dc, double left, double right, double from, double to)
    {
        dc.PushClip(new RectangleGeometry(new(from, BandTop, to - from, BandHeight), 5, 5));
        dc.DrawRectangle(RailBrush, null, new(Math.Max(from, left), BandTop, Math.Max(0, Math.Min(to, right) - Math.Max(from, left)), BandHeight));
        var cell = CellWidth;
        var (first, last) = Cells(left, right, cell);
        for (var i = first; i <= last; i++)
        {
            var area = new Rect(from + i * cell, BandTop, cell, BandHeight);
            if (frames?.Nearest(CellTime(i, cell)) is { } image) dc.DrawImage(image, area);
            dc.DrawRectangle(CellEdge, null, new(area.Right - 0.5, BandTop, 1, BandHeight));
        }
        dc.Pop();
        RequestFrames();
    }

    void DrawRange(DrawingContext dc, double from, double to)
    {
        var (a, b) = (X(SelectionStart), X(SelectionEnd));
        if (a > from) dc.DrawRectangle(Veil, null, new(from - 1, BandTop - 1, a - from + 1, BandHeight + 2));
        if (b < to) dc.DrawRectangle(Veil, null, new(b, BandTop - 1, to - b + 1, BandHeight + 2));
        dc.DrawRectangle(RangeBrush, null, new(a, BandTop - 3, Math.Max(0, b - a), 2));
        dc.DrawRectangle(RangeBrush, null, new(a, BandTop + BandHeight + 1, Math.Max(0, b - a), 2));
    }

    void DrawHandles(DrawingContext dc)
    {
        if (Handles() is not var (start, end)) return;
        foreach (var h in new[] { start, end })
        {
            dc.DrawRoundedRectangle(RangeBrush, null, h, 3, 3);
            dc.DrawRectangle(Brushes.White, null, new(h.X + h.Width / 2 - 0.75, h.Y + h.Height * 0.3, 1.5, h.Height * 0.4));
        }
    }

    void DrawMarkers(DrawingContext dc, double left, double right)
    {
        foreach (var m in markers)
        {
            var x = X(m.Time);
            if (x < left - 10 || x > right + 10) continue;
            var (fill, r) = (Fill(m.Color), m.Number > 0 && m.Number == selectedMarker ? 5 : 3.5);
            dc.DrawRectangle(fill, null, new(x - 1, BandTop, 2, BandHeight));
            dc.DrawEllipse(fill, new Pen(Brushes.White, 1), new(x, BandTop), r, r);
        }
    }

    /// <summary>現在位置の線と、その上の時刻。</summary>
    void DrawHead(DrawingContext dc, double left, double right, double head)
    {
        dc.DrawRectangle(Brushes.White, null, new(head - 2, BandTop - 2, 4, BandHeight + 4));
        dc.DrawRectangle(InkBrush, null, new(head - 1, BandTop - 2, 2, BandHeight + 4));
        if (head < left || head > right) return;
        var text = Text(TimeText.Position(TimeSpan.FromSeconds(Value)));
        var width = text.Width + 10;
        var x = Math.Clamp(head - width / 2, left, Math.Max(left, right - width));
        dc.DrawRoundedRectangle(IsKeyboardFocused ? AccentBrush : InkBrush, null, new(x, 0, width, 16), 4, 4);
        dc.DrawText(text, new(x + 5, 8 - text.Height / 2));
    }

    FormattedText Text(string text) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            11, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    static SolidColorBrush Fill(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
