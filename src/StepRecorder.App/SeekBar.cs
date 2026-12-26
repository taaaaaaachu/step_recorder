using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using StepRecorder.Core;
using Geometry = StepRecorder.Core.Geometry;

namespace StepRecorder.App;

/// <summary>シークバーの見た目。</summary>
public enum SeekBarLook
{
    /// <summary>細いバーと、ステップの番号の付いた丸。</summary>
    Pins,
    /// <summary>動画のコマを並べた帯。</summary>
    Film,
    /// <summary>操作の多さの波形。</summary>
    Wave,
    /// <summary>画面ごとに色分けした帯。</summary>
    Chapters,
    /// <summary>触ると太くなる細い線。</summary>
    Slim,
}

/// <summary>シークバーの目印。Number が 0 なら番号を出さず、押しても選べない。</summary>
public sealed record SeekMarker(double Time, int Number, string Screen, string Text, Color Color);

/// <summary>動画のシークバー。値は秒。使う区間(SelectionStart〜SelectionEnd)は両端をつかんで動かせる。</summary>
public sealed class SeekBar : Slider
{
    const double Inset = 12; // 両端の、時刻に当てない幅。App.xaml のつまみの幅の半分
    const double HandleWidth = 9, SnapDistance = 5, NearDistance = 8;

    enum Drag { None, Seek, Start, End, Marker }

    /// <summary>このビルドの見た目(ビルドの -p:SeekBarLook で決まる)。</summary>
    public static readonly SeekBarLook BuildLook = Enum.TryParse<SeekBarLook>(
        typeof(SeekBar).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "SeekBarLook")?.Value, out var look) ? look : SeekBarLook.Pins;

    public static string LookName(SeekBarLook look) => look switch
    {
        SeekBarLook.Pins => "番号ピン",
        SeekBarLook.Film => "フィルム",
        SeekBarLook.Wave => "波形",
        SeekBarLook.Chapters => "画面の色分け",
        _ => "細い線",
    };

    static readonly Color Accent = Color.FromRgb(0x25, 0x63, 0xEB), Ink = Color.FromRgb(0x1F, 0x29, 0x37), Rail = Color.FromRgb(0xD3, 0xD8, 0xE0), RangeColor = Color.FromRgb(0xF5, 0x9E, 0x0B);
    static readonly Color[] ChapterColors =
    [
        Color.FromRgb(0x3B, 0x82, 0xF6), Color.FromRgb(0x10, 0xB9, 0x81), Color.FromRgb(0xA8, 0x55, 0xF7), Color.FromRgb(0xEC, 0x48, 0x99),
        Color.FromRgb(0x06, 0xB6, 0xD4), Color.FromRgb(0x84, 0xCC, 0x16), Color.FromRgb(0x63, 0x66, 0xF1), Color.FromRgb(0xF9, 0x73, 0x16),
    ];
    static readonly Brush AccentBrush = Fill(Accent), InkBrush = Fill(Ink), RailBrush = Fill(Rail), RangeBrush = Fill(RangeColor), Veil = Fill(Color.FromArgb(0xB4, 0xFA, 0xFA, 0xFA)), Ghost = Fill(Color.FromArgb(0x80, 0x1F, 0x29, 0x37));

    SeekBarLook look;
    IReadOnlyList<SeekMarker> markers = [];
    IReadOnlyList<double> activity = [];
    int selectedMarker;

    FrameStrip? frames;
    readonly List<FrameStrip> oldFrames = [];
    double aspect = 16.0 / 9;
    ScrollViewer? scroller;

    Drag drag;
    double grab; // つかんだ所と端のずれ
    (double Start, double End) before;
    int pressedMarker;
    double? hover; // マウスの X。離れていれば null
    Point hoverAt;
    readonly List<(Rect Area, IReadOnlyList<int> Numbers)> pins = []; // 描いた丸の場所
    double[] density = [];
    (double Min, double Max, double Bin)? densityKey; // density を計算したときの範囲。null なら計算し直す

    readonly Popup bubble;
    readonly Image bubbleImage = new() { Stretch = Stretch.Uniform, Margin = new(0, 0, 0, 5) };
    readonly TextBlock bubbleTime = new() { FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock bubbleText = new() { TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center };

    /// <summary>番号の付いた目印が押された。</summary>
    public event Action<int>? MarkerClicked;
    /// <summary>使う区間の端を動かし終えた。動かさなかった方は null。</summary>
    public event Action<double?, double?>? RangeChanged;

    /// <summary>区間はこれより短くできない(秒)。</summary>
    public double MinRange { get; set; } = 0.1;

    public SeekBar()
    {
        IsMoveToPointEnabled = true;
        FocusVisualStyle = null; // つまみの輪で示す
        var text = new StackPanel { MaxWidth = 240 };
        foreach (var e in new UIElement[] { bubbleImage, bubbleTime, bubbleText }) text.Children.Add(e);
        foreach (var t in new[] { bubbleTime, bubbleText }) t.Foreground = Brushes.White;
        bubble = new Popup
        {
            AllowsTransparency = true, IsHitTestVisible = false, Placement = PlacementMode.Relative, PlacementTarget = this,
            Child = new Border { Background = Fill(Color.FromArgb(0xF0, 0x1F, 0x29, 0x37)), CornerRadius = new(6), Padding = new(6, 5, 6, 5), Child = text },
        };
        Look = BuildLook;
        Loaded += (_, _) => Follow(FindScroller());
        Unloaded += (_, _) => Follow(null);
        IsVisibleChanged += (_, _) => { if (!IsVisible) HideBubble(); };
    }

    public SeekBarLook Look
    {
        get => look;
        set
        {
            look = value;
            Height = value switch { SeekBarLook.Pins => 46, SeekBarLook.Film => 68, SeekBarLook.Wave => 54, SeekBarLook.Chapters => 48, _ => 28 };
            InvalidateVisual();
        }
    }

    /// <summary>目印(時刻順にして持つ)。</summary>
    public IReadOnlyList<SeekMarker> Markers
    {
        get => markers;
        set { markers = [.. value.OrderBy(m => m.Time)]; densityKey = null; InvalidateVisual(); }
    }

    /// <summary>操作のあった時刻。波形にする。</summary>
    public IReadOnlyList<double> Activity
    {
        get => activity;
        set { activity = value; densityKey = null; InvalidateVisual(); }
    }

    /// <summary>選んでいる目印の番号。</summary>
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
        look == SeekBarLook.Slim ? TimeAt(x) : Math.Clamp(SeekBarMath.Snap(TimeAt(x), markers.Where(m => m.Number > 0).Select(m => m.Time), SnapDistance * SecondsPerPixel), Minimum, Maximum);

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
        var (top, height) = Band();
        var tall = Math.Max(height + 6, 18); // 細いバーでもつかめる高さ
        var y = top + (height - tall) / 2;
        return (new(X(SelectionStart) - HandleWidth, y, HandleWidth, tall), new(X(SelectionEnd), y, HandleWidth, tall));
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
        pressedMarker = PinAt(p);
        var over = HandleAt(p);
        drag = pressedMarker > 0 ? Drag.Marker : over != Drag.None ? over : Drag.Seek;
        grab = drag switch { Drag.Start => p.X - X(SelectionStart), Drag.End => p.X - X(SelectionEnd), _ => 0 };
        if (drag == Drag.Seek) Value = Snapped(p.X);
        InvalidateVisual();
    }

    int PinAt(Point p)
    {
        if (pins.FirstOrDefault(h => h.Area.Contains(p)).Numbers is not { } numbers) return 0;
        // まとめた丸は、押すたびに中のものを順に選ぶ
        var i = numbers.ToList().IndexOf(selectedMarker);
        return numbers[(i + 1) % numbers.Count];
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
        Cursor = PinAt(p) > 0 ? Cursors.Hand : drag is Drag.Start or Drag.End || drag == Drag.None && HandleAt(p) != Drag.None ? Cursors.SizeWE : null;
        (hover, hoverAt) = (p.X, p);
        ShowBubble();
        InvalidateVisual();
    }

    void DragRange(double x)
    {
        var t = Math.Round(Snapped(x), 3); // 端数で 0.1 秒小さく表示されないようにする
        var original = drag == Drag.Start ? before.Start : before.End;
        if (Math.Abs(x - X(original)) < 1 || Math.Abs(t - original) < 0.001) t = original; // 元の所に戻したら、変えていないことにする
        if (drag == Drag.Start) SelectionStart = t = Math.Max(Minimum, Math.Min(t, before.End - MinRange));
        else SelectionEnd = t = Math.Min(Maximum, Math.Max(t, before.Start + MinRange));
        Value = t;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (drag == Drag.None) return;
        e.Handled = true;
        Release(e.GetPosition(this));
    }

    internal void Release(Point p)
    {
        var (done, pressed, range) = (drag, pressedMarker, (Start: SelectionStart, End: SelectionEnd));
        drag = Drag.None; // 先に終えておき、マウスを放したときに区間を戻さない
        ReleaseMouseCapture();
        if (done == Drag.Marker) { if (PinAt(p) == pressed) MarkerClicked?.Invoke(pressed); }
        else if (done == Drag.Start && range.Start != before.Start) RangeChanged?.Invoke(range.Start, null);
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
        if (drag is Drag.Seek or Drag.Start or Drag.End) x = X(Value); // 吸い付きや区間の限界も入れた、実際に決まる時刻を出す
        var time = drag == Drag.None ? TimeAt(x) : Value;
        bubbleTime.Text = TimeText.Position(TimeSpan.FromSeconds(time));
        var pin = drag is Drag.Seek or Drag.Start or Drag.End ? null : pins.FirstOrDefault(h => h.Area.Contains(hoverAt)).Numbers;
        var near = pin != null ? markers.First(m => m.Number == (pin.Contains(selectedMarker) ? selectedMarker : pin[0])) : NearMarker(x);
        var text = look == SeekBarLook.Slim ? ""
            : near != null ? string.Join("\n", new[] { near.Number > 0 ? $"{near.Number}. {near.Screen}" : near.Screen, near.Text }.Where(s => s != ""))
            : look == SeekBarLook.Chapters ? ChapterList().LastOrDefault(c => c.Start <= time)?.Name ?? "" : "";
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
        var show = look != SeekBarLook.Slim && drag == Drag.None && frames != null;
        bubbleImage.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        (bubbleImage.Width, bubbleImage.Height) = aspect >= 16.0 / 9 ? (208.0, 208 / aspect) : (117 * aspect, 117.0); // 読めるまでも場所を取り、吹き出しが動かないようにする
        var at = BubbleFrameTime();
        if ((frames!.Exact(at) ?? frames.Nearest(at)) is { } image) bubbleImage.Source = image;
        RequestFrames();
    }

    // ---- 描く ----

    /// <summary>バーの本体の上端と高さ。区間の端もここに合わせる。</summary>
    internal (double Top, double Height) Band() => look switch
    {
        SeekBarLook.Pins => Thick(34, 4, 8),
        SeekBarLook.Film => (19, 45),
        SeekBarLook.Wave => (4, 38),
        SeekBarLook.Chapters => Thick(28, 10, 14),
        _ => Thick(14, 3, 8),
    };

    bool Active => hover != null || drag != Drag.None || IsKeyboardFocused;
    (double, double) Thick(double center, double rest, double active) => Active ? (center - active / 2, active) : (center - rest / 2, rest);

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ValueProperty || e.Property == MinimumProperty || e.Property == MaximumProperty || e.Property == SelectionStartProperty
            || e.Property == SelectionEndProperty || e.Property == IsSelectionRangeEnabledProperty || e.Property == IsKeyboardFocusedProperty) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new(RenderSize)); // どこを押しても受け取る
        pins.Clear();
        if (ActualWidth <= 2 * Inset) return;
        var (left, right) = Seen();
        var (top, height) = Band();
        var (from, to, head) = (X(Minimum), X(Maximum), X(Value));
        switch (look)
        {
            case SeekBarLook.Film: DrawFilm(dc, left, right, top, height); break;
            case SeekBarLook.Wave: DrawWave(dc, left, right, top, height, head); break;
            case SeekBarLook.Chapters: DrawChapters(dc, left, right, top, height, head); break;
            default:
                Bar(dc, RailBrush, from, to, top, height);
                if (head > from) Bar(dc, AccentBrush, from, head, top, height);
                break;
        }
        if (IsSelectionRangeEnabled) DrawRange(dc, from, to, top, height);
        DrawMarkers(dc, left, right, top, height);
        if (hover is { } x && drag == Drag.None && x >= from && x <= to) dc.DrawRectangle(Ghost, null, new(x - 0.5, top - 2, 1, height + 4));
        DrawHead(dc, left, right, top, height, head);
        DrawHandles(dc); // 区間の頭にいるつまみに隠れないよう、最後に描く
    }

    static void Bar(DrawingContext dc, Brush brush, double from, double to, double top, double height)
    {
        if (to > from) dc.DrawRoundedRectangle(brush, null, new(from, top, to - from, height), height / 2, height / 2);
    }

    double CellWidth(double height) => Math.Max(24, height * aspect);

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
        if (hover != null && drag == Drag.None && look != SeekBarLook.Slim) want.Add(BubbleFrameTime());
        if (look == SeekBarLook.Film)
        {
            var (left, right) = Seen();
            var cell = CellWidth(Band().Height);
            var (first, last) = Cells(left, right, cell);
            for (var i = first; i <= last; i++) want.Add(CellTime(i, cell));
        }
        frames.Want(want);
    }

    void DrawFilm(DrawingContext dc, double left, double right, double top, double height)
    {
        var (from, to) = (X(Minimum), X(Maximum));
        dc.PushClip(new RectangleGeometry(new(from, top, to - from, height), 5, 5));
        dc.DrawRectangle(RailBrush, null, new(Math.Max(from, left), top, Math.Max(0, Math.Min(to, right) - Math.Max(from, left)), height));
        var cell = CellWidth(height);
        var (first, last) = Cells(left, right, cell);
        for (var i = first; i <= last; i++)
        {
            var area = new Rect(from + i * cell, top, cell, height);
            if (frames?.Nearest(CellTime(i, cell)) is { } image) dc.DrawImage(image, area);
            dc.DrawRectangle(Fill(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF)), null, new(area.Right - 0.5, top, 1, height));
        }
        dc.Pop();
        RequestFrames();
    }

    void DrawWave(DrawingContext dc, double left, double right, double top, double height, double head)
    {
        const double Step = 5, Width = 3;
        var bin = Math.Max(Step * SecondsPerPixel, 0.5);
        if (densityKey != (Minimum, Maximum, bin))
        {
            density = SeekBarMath.Density(activity.Count > 0 ? activity : markers.Select(m => m.Time), Minimum, Maximum, bin); // 操作の記録が無い動画では、ステップの多さにする
            densityKey = (Minimum, Maximum, bin);
        }
        var to = X(Maximum);
        for (var i = Math.Max(0, (int)((left - Inset) / Step)); ; i++)
        {
            var x = Inset + i * Step;
            if (x + Width > Math.Min(to, right)) break;
            var h = Math.Max(3, height * SeekBarMath.Sample(density, (x + Width / 2 - Inset) * SecondsPerPixel / bin));
            dc.DrawRoundedRectangle(x + Width / 2 <= head ? AccentBrush : RailBrush, null, new(x, top + height - h, Width, h), 1.5, 1.5);
        }
    }

    IReadOnlyList<SeekBarMath.Chapter> ChapterList() =>
        SeekBarMath.Chapters(markers.Where(m => m.Number > 0).Select(m => (m.Time, m.Screen)), Minimum, Maximum);

    void DrawChapters(DrawingContext dc, double left, double right, double top, double height, double head)
    {
        var chapters = ChapterList();
        var colors = new Dictionary<string, Color>();
        foreach (var c in chapters)
        {
            if (!colors.TryGetValue(c.Name, out var color)) colors[c.Name] = color = ChapterColors[colors.Count % ChapterColors.Length];
            var (x1, x2) = (X(c.Start), X(c.End));
            if (c.End < Maximum) x2 = Math.Max(x1 + 1, x2 - 2); // 区切りのすき間
            if (x2 < left || x1 > right) continue;
            var area = new Rect(x1, top, x2 - x1, height);
            dc.DrawRoundedRectangle(Fill(Color.FromArgb(0x55, color.R, color.G, color.B)), null, area, 3, 3);
            if (head > x1) dc.DrawRoundedRectangle(Fill(color), null, new(x1, top, Math.Min(head, x2) - x1, height), 3, 3);
            var (labelLeft, labelRight) = (Math.Max(x1, left), Math.Min(x2, right));
            if (c.Name == "" || labelRight - labelLeft < 36) continue;
            var label = Text(c.Name, 11, Fill(Color.FromRgb((byte)(color.R * 0.6), (byte)(color.G * 0.6), (byte)(color.B * 0.6))));
            label.MaxTextWidth = labelRight - labelLeft - 4;
            label.MaxLineCount = 1;
            label.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(label, new(labelLeft + 2, 2));
        }
    }

    void DrawRange(DrawingContext dc, double from, double to, double top, double height)
    {
        var (a, b) = (X(SelectionStart), X(SelectionEnd));
        if (a > from) dc.DrawRectangle(Veil, null, new(from - 1, top - 1, a - from + 1, height + 2));
        if (b < to) dc.DrawRectangle(Veil, null, new(b, top - 1, to - b + 1, height + 2));
        dc.DrawRectangle(RangeBrush, null, new(a, top - 3, Math.Max(0, b - a), 2));
        dc.DrawRectangle(RangeBrush, null, new(a, top + height + 1, Math.Max(0, b - a), 2));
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

    void DrawMarkers(DrawingContext dc, double left, double right, double top, double height)
    {
        if (look == SeekBarLook.Pins)
        {
            DrawPins(dc, top);
            foreach (var m in markers.Where(m => m.Number == 0)) Dot(m, 20, 3);
            return;
        }
        foreach (var m in markers)
        {
            var (x, selected) = (X(m.Time), m.Number > 0 && m.Number == selectedMarker);
            if (x < left - 10 || x > right + 10) continue;
            switch (look)
            {
                case SeekBarLook.Film:
                    dc.DrawRectangle(Fill(m.Color), null, new(x - 1, top, 2, height));
                    Dot(m, top, selected ? 5 : 3.5);
                    break;
                case SeekBarLook.Wave: Dot(m, top + height + 7, selected ? 5 : 3); break;
                case SeekBarLook.Chapters: Dot(m, 42, selected ? 5 : 3); break;
                default: Dot(m, 24, selected ? 3.5 : 2); break;
            }
        }

        void Dot(SeekMarker m, double y, double r)
        {
            if (X(m.Time) is var x && x >= left - 10 && x <= right + 10) dc.DrawEllipse(Fill(m.Color), new Pen(Brushes.White, 1), new(x, y), r, r);
        }
    }

    void DrawPins(DrawingContext dc, double barTop)
    {
        const double Center = 13, R = 10;
        var list = markers.Where(m => m.Number > 0).ToList();
        foreach (var c in SeekBarMath.Clusters([.. list.Select(m => X(m.Time))], 2 * R + 3, 4 * R + 6))
        {
            var group = list.GetRange(c.First, c.Count);
            var shown = group.Find(m => m.Number == selectedMarker) ?? group[0];
            var selected = shown.Number == selectedMarker;
            var label = Text(c.Count == 1 ? $"{shown.Number}" : $"{shown.Number} +{c.Count - 1}", 11, Brushes.White, FontWeights.SemiBold);
            var x = X(group[0].Time);
            var width = Math.Max(2 * R, label.Width + 10);
            var area = new Rect(Math.Clamp(x - R, 0, Math.Max(0, ActualWidth - width)), Center - R, width, 2 * R);
            dc.DrawRectangle(Fill(shown.Color), null, new(x - 0.75, Center, 1.5, barTop - Center));
            if (selected) dc.DrawRoundedRectangle(InkBrush, null, Rect.Inflate(area, 2.5, 2.5), R + 2.5, R + 2.5);
            dc.DrawRoundedRectangle(Fill(shown.Color), new Pen(Brushes.White, 1), area, R, R);
            dc.DrawText(label, new(area.X + (width - label.Width) / 2, Center - label.Height / 2));
            pins.Add((area, [.. group.Select(m => m.Number)]));
        }
    }

    void DrawHead(DrawingContext dc, double left, double right, double top, double height, double head)
    {
        if (look is SeekBarLook.Film or SeekBarLook.Wave)
        {
            dc.DrawRectangle(Brushes.White, null, new(head - 2, top - 2, 4, height + 4));
            dc.DrawRectangle(InkBrush, null, new(head - 1, top - 2, 2, height + 4));
        }
        if (look == SeekBarLook.Film)
        {
            var text = Text(TimeText.Position(TimeSpan.FromSeconds(Value)), 11, Brushes.White, FontWeights.SemiBold);
            var width = text.Width + 10;
            var x = Math.Clamp(head - width / 2, left, Math.Max(left, right - width));
            if (head >= left && head <= right)
            {
                dc.DrawRoundedRectangle(IsKeyboardFocused ? AccentBrush : InkBrush, null, new(x, 0, width, 16), 4, 4);
                dc.DrawText(text, new(x + 5, 8 - text.Height / 2));
            }
            return;
        }
        if (look == SeekBarLook.Wave) { dc.DrawEllipse(IsKeyboardFocused ? AccentBrush : InkBrush, new Pen(Brushes.White, 1.5), new(head, top), 4.5, 4.5); return; }
        if (look == SeekBarLook.Slim && !Active) return;
        var r = look == SeekBarLook.Slim ? 6 : 7;
        if (IsKeyboardFocused) dc.DrawEllipse(Fill(Color.FromArgb(0x40, Accent.R, Accent.G, Accent.B)), null, new(head, top + height / 2), r + 4, r + 4);
        dc.DrawEllipse(look == SeekBarLook.Chapters ? InkBrush : AccentBrush, new Pen(Brushes.White, 2), new(head, top + height / 2), r, r);
    }

    FormattedText Text(string text, double size, Brush brush, FontWeight? weight = null) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily, FontStyles.Normal, weight ?? FontWeights.Normal, FontStretches.Normal),
            size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    static SolidColorBrush Fill(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
