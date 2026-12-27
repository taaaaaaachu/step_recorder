using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using StepRecorder.Core;
using Geometry = StepRecorder.Core.Geometry;
using MouseAction = StepRecorder.Core.MouseAction;

namespace StepRecorder.App;

public partial class EditorWindow : Window, ISessionGuard
{
    /// <summary>一覧の1行。</summary>
    sealed record StepView(Step Step, BitmapSource? Thumb, string Header, string Summary, Screen Screen);

    enum Drag { None, New, Move, Resize }

    readonly Session session;
    readonly string dir;
    readonly Dictionary<string, BitmapSource?> thumbs = [];
    readonly List<string> maybeUnused = []; // 消したステップや足したフレームのファイル。閉じるとき、保存した記録が使っていなければ消す
    HashSet<string> savedFiles; // 保存してある session.json が使っているファイル
    readonly Dictionary<FullVideo, (TimeSpan Duration, int Width, int Height)> fullInfo = []; // 読めた全編の動画
    readonly SessionHistory history = new();
    bool dirty, loading;
    bool textCheckpointed; // 文字の編集は、欄で編集を始めてから終えるまでを1回分として控える

    // 画像上のドラッグ
    Drag drag;
    Point dragStart;
    PixelRect? dragOrigin, preview;
    int selectedHighlight = -1;

    // ズーム。fit のときは表示欄の大きさに合わせて自動で変える
    const double MinZoom = 0.1, MaxZoom = 8, ZoomStep = 1.25;
    double zoom = 1;
    bool fit = true;

    Step? Current => (Steps.SelectedItem as StepView)?.Step;

    /// <summary>
    /// マウスカーソルのあるモニター(記録を止めたバーのある画面)の真ん中に、作業領域に収めて置く。見える前に物理ピクセルで置く。
    /// CenterScreen は作った時点(メイン画面)の拡大率で大きさを決めるので、拡大率の小さいモニターではタイトルバーが画面の外に出る。
    /// 移ると拡大率に合わせて大きさが変わるので、移してから大きさを見る(RecordBar と同じ)。
    /// </summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (SavedPlacement.Restore(this, savedBounds)) return; // 前回閉じたときの位置と大きさ
        Native.GetCursorPos(out var cursor);
        if (Monitors.Info(Native.MonitorFromPoint(cursor, Native.MONITOR_DEFAULTTONEAREST)) is not { } info) return;
        var work = info.rcWork;
        const uint flags = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE;
        Native.SetWindowPos(hwnd, 0, work.Left, work.Top, 0, 0, flags | Native.SWP_NOSIZE);
        if (!Native.GetWindowRect(hwnd, out var r)) return;
        var to = Geometry.CenterIn(work.ToPixelRect(), r.Width, r.Height);
        Native.SetWindowPos(hwnd, 0, to.X, to.Y, to.Width, to.Height, flags);
    }

    /// <summary>unsaved は、session をまだ保存できていないか(閉じるときに保存を確かめる)。</summary>
    public EditorWindow(Session session, string dir, GroupMode mode, bool unsaved = false)
    {
        InitializeComponent();
        Player.Ended += Player_Ended;
        Player.Failed += Player_Failed;
        // Slider はクリックを自分で処理済みにしてフォーカスを取らないので、処理済みでも受け取ってフォーカスを移す(押したらそのまま ←→ でコマ送り)
        TimeSlider.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) => Touch(TimeSlider)), handledEventsToo: true);
        ClipSlider.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) => Touch(ClipSlider)), handledEventsToo: true);
        TimeSlider.GotKeyboardFocus += (_, _) => touched = TimeSlider;
        ClipSlider.GotKeyboardFocus += (_, _) => touched = ClipSlider;
        this.session = session;
        this.dir = dir;
        dirty = unsaved;
        savedFiles = FilesOf(session);
        Title = $"step_recorder 編集 — {dir}";
        loading = true;
        Group.SelectedIndex = (int)mode;
        foreach (var speed in PlaybackSpeed.Choices) SpeedBox.Items.Add(PlaybackSpeed.Label(speed));
        var settings = Settings.Load(Settings.DefaultPath);
        savedBounds = settings.EditorBounds;
        if (settings.EditorMaximized) WindowState = WindowState.Maximized;
        ClipFormatBox.SelectedIndex = (int)settings.ClipFormat;
        var ratio = Math.Clamp(settings.StepListRatio, 0.05, 0.95);
        StepListColumn.Width = new GridLength(ratio, GridUnitType.Star);
        EditColumn.Width = new GridLength(1 - ratio, GridUnitType.Star);
        loading = false;
        foreach (var v in session.Videos)
        {
            // 消された・壊れた動画はタイムラインに出さない。ほかのステップは編集できるように開く
            try { if (VideoClips.Info(FullPath(v.File)) is { Width: > 0, Height: > 0 } info) fullInfo[v] = info; }
            catch (Exception) { }
        }
        if (fullInfo.Count > 0)
        {
            foreach (var v in session.Videos.Where(fullInfo.ContainsKey))
                FullVideoBox.Items.Add(new ComboBoxItem { Content = $"録画 {session.Videos.IndexOf(v) + 1}", Tag = v });
            FullVideoBox.Visibility = fullInfo.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            SelectFullVideo(session.Videos.First(fullInfo.ContainsKey));
        }
        RefreshList(0);
        if (session.Steps.Count == 0 && full != null) ShowVideoView(); // 動画だけの記録
    }

    // ---- 一覧 ----

    /// <summary>
    /// 一覧を作り直し、session.Steps の select 番目を選ぶ。画面一覧モードでは出力と同じく画面ごとに区切る。スクロール位置は保つ。
    /// rowsOnly なら、選んでいるステップの表示(見ている時刻や選んだ枠など)は変えない。regrouped は区切り方を変えたか(前のスクロール位置は意味がない)。
    /// </summary>
    void RefreshList(int select, bool rowsOnly = false, bool regrouped = false)
    {
        UpdateTicks();
        var scroller = Descendant<ScrollViewer>(Steps);
        var (offset, selected, focused) = (scroller?.VerticalOffset ?? 0, Steps.SelectedIndex, Steps.IsKeyboardFocusWithin);
        var items = session.Steps.Select((s, i) =>
        {
            var thumb = Thumb(s);
            return new StepView(s, thumb, $"{i + 1}. {s.ScreenName}{VideoMark(s)}{(thumb == null ? "  ⚠ 画像を読めません" : "")}", s.Description, Export.ScreenOf(s));
        }).ToList();
        keepStep = rowsOnly;
        Steps.ItemsSource = items;
        var view = CollectionViewSource.GetDefaultView(items);
        if ((GroupMode)Group.SelectedIndex == GroupMode.ByScreen) view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(StepView.Screen)));
        if (items.Count > 0) Steps.SelectedItem = items[Math.Clamp(select, 0, items.Count - 1)];
        else ShowStep(null);
        keepStep = false;
        if (scroller == null) return; // まだ表示していない
        Steps.UpdateLayout(); // 中身の高さが決まってからでないと、先頭に丸められる
        if (!regrouped) scroller.ScrollToVerticalOffset(offset);
        Steps.UpdateLayout();
        // 選んだ位置が変わったときだけ、見える所まで動かす(説明を書き終えただけでは動かさない)
        if ((regrouped || Steps.SelectedIndex != selected) && Steps.SelectedItem is { } item) Steps.ScrollIntoView(item);
        if (!focused) return;
        // 続けてキーで操作できるよう、作り直して外れたフォーカスを戻す
        Steps.UpdateLayout();
        if (Steps.ItemContainerGenerator.ContainerFromItem(Steps.SelectedItem) is ListBoxItem row) row.Focus();
        else Steps.Focus();
    }

    static T? Descendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as T ?? Descendant<T>(child)) is { } found) return found;
        }
        return null;
    }

    static string VideoMark(Step s) =>
        s.VideoFile == null ? "" : s.Speed == 1 ? "  ▶ 動画" : $"  ▶ {PlaybackSpeed.Label(s.Speed)}"; // 一覧の幅に収まる長さに

    /// <summary>選んでいるステップの、session.Steps での位置(一覧の表示順とは限らない)。</summary>
    int CurrentIndex => Current is { } s ? session.Steps.IndexOf(s) : -1;

    BitmapSource? Thumb(Step s)
    {
        // ponytail: 読む幅は固定。一覧をとても広げる(サムネイルが 240 を超える)と、拡大率 200% ではぼやける。困ったら幅に応じて読み直す
        if (!thumbs.TryGetValue(s.ImageFile, out var t) && (t = Load(s, 480)) != null) thumbs[s.ImageFile] = t;
        return t;
    }

    /// <summary>画像を読む。ファイルをロックしないよう OnLoad で読み切る。無いか、壊れているなどで読めなければ null(ほかのステップは編集できるように)。</summary>
    BitmapSource? Load(Step s, int decodeWidth = 0)
    {
        var path = System.IO.Path.Combine(dir, s.ImageFile);
        if (!File.Exists(path)) return null;
        try
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.UriSource = new Uri(path);
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            if (decodeWidth > 0) b.DecodePixelWidth = decodeWidth;
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception) { return null; }
    }

    bool keepStep; // 一覧の行だけを作り直している

    void Steps_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!keepStep) ShowStep(Current);
    }

    /// <summary>サムネイルを一覧の幅に合わせて大きくする。既定の幅(約 320)で 110。</summary>
    void Steps_SizeChanged(object sender, SizeChangedEventArgs e) => Steps.Resources["ThumbWidth"] = Math.Max(110, e.NewSize.Width * 0.34);

    /// <summary>欄の文章を入れ替える。欄の Ctrl+Z で前のステップの文章に戻らないよう、欄の取り消し履歴も消す。</summary>
    internal static void SetText(TextBox box, string text)
    {
        box.Text = text;
        box.IsUndoEnabled = false; // 切ると履歴が消える
        box.IsUndoEnabled = true;
    }

    void ShowStep(Step? s)
    {
        CancelDrag();
        loading = true;
        SetText(ScreenName, s?.ScreenName ?? "");
        SetText(Description, s?.Description ?? "");
        SpeedBox.SelectedIndex = Array.IndexOf(PlaybackSpeed.Choices, s?.Speed ?? 1);
        FpsBox.ItemsSource = null;
        if (s?.VideoFile is { } video && RecordedFps(video) is { } recorded)
        {
            FpsBox.ItemsSource = FrameRate.UpTo(recorded).Select(FrameRate.Label).ToList();
            FpsBox.SelectedIndex = Array.IndexOf(FrameRate.UpTo(recorded), s.FpsFor(recorded));
        }
        ScreenName.IsEnabled = Description.IsEnabled = s != null;
        loading = false;
        selectedHighlight = -1;
        LeaveVideoView();
        StopClip();
        ShowClipBar(s);
        ShowStage(s);
        ToolAdd.IsEnabled = s?.VideoFile == null; // 動画には強調枠を付けない
        if (s?.VideoFile != null && ToolAdd.IsChecked == true) ToolSelect.IsChecked = true;
        if (s?.VideoTime is { } t && session.FullVideo(s.TimelineVideo) is { } v) // タイムラインもその全編のその時刻へ
        {
            SelectFullVideo(v);
            MoveSlider(t);
        }
        TimeSlider.SelectedMarker = CurrentIndex + 1;
        Picture.Source = s == null ? null : Load(s);
        if (fit) FitZoom();
        else Redraw();
    }

    /// <summary>表示欄の大きさと、動画のボタン・チェックをステップに合わせる。</summary>
    void ShowStage(Step? s)
    {
        SpeedBox.Visibility = FpsBox.Visibility = KeysBox.Visibility = MouseBox.Visibility = AudioBox.Visibility = s?.VideoFile != null ? Visibility.Visible : Visibility.Collapsed;
        if (s?.VideoFile != null) ShowOverlayBoxes(s);
        // 画像は撮影時のピクセル寸法で置き、ズームは拡大縮小の変換だけで行う。座標はそのまま画像内のピクセル
        if (s != null) SetStageSize(s.ImageWidth, s.ImageHeight);
    }

    void Move(int delta)
    {
        var i = CurrentIndex;
        var j = i + delta;
        if (i < 0 || j < 0 || j >= session.Steps.Count) return;
        Checkpoint();
        (session.Steps[i], session.Steps[j]) = (session.Steps[j], session.Steps[i]);
        RefreshList(j);
    }

    void Up_Click(object sender, RoutedEventArgs e) => Move(-1);
    void Down_Click(object sender, RoutedEventArgs e) => Move(1);

    void DeleteStep_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } s) return;
        var i = CurrentIndex;
        Checkpoint();
        session.Steps.Remove(s);
        maybeUnused.Add(s.ImageFile); // ファイルは閉じるときに消す(元に戻したものは消さない)
        if (s.VideoFile != null) maybeUnused.Add(s.VideoFile);
        RefreshList(i);
    }

    // ---- 文字の編集 ----

    void ScreenName_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (loading || Current is not { } s) return;
        TextCheckpoint();
        s.ScreenName = ScreenName.Text;
    }

    void Description_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (loading || Current is not { } s) return;
        TextCheckpoint();
        s.Description = Description.Text.ReplaceLineEndings("\n");
    }

    void TextCheckpoint()
    {
        dirty = true; // 欄にいるまま保存したあとの続きも、未保存にする
        if (textCheckpointed) return;
        Checkpoint();
        textCheckpointed = true;
    }

    void Field_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!textCheckpointed) return;
        textCheckpointed = false;
        // 一覧のステップを押して離れたときは、選び終えてから作り直す(先に作り直すと、押した行が無くなって選べない)
        if (Steps.IsKeyboardFocusWithin) Dispatcher.BeginInvoke(() => RefreshList(CurrentIndex, rowsOnly: true));
        else RefreshList(CurrentIndex, rowsOnly: true);
    }

    // ---- 強調枠とトリミング ----

    /// <summary>画面上の数ピクセルを画像のピクセルに換算する(枠線の太さやつまみの大きさを、ズームに関係なく一定に見せるため)。</summary>
    double ScreenToImage(double px) => px / zoom;

    // ---- ズーム ----

    /// <summary>ズームを変える。anchor(表示欄内の位置)を渡すと、そこに映っている画像上の点が動かないようにスクロールする。</summary>
    void SetZoom(double z, Point? anchor = null)
    {
        var at = anchor ?? new Point(Scroller.ViewportWidth / 2, Scroller.ViewportHeight / 2);
        var imagePoint = Scroller.TranslatePoint(at, Stage);
        zoom = Math.Clamp(z, MinZoom, MaxZoom);
        Zoom.ScaleX = Zoom.ScaleY = zoom;
        ZoomLabel.Text = $"{zoom * 100:0}%";
        Scroller.UpdateLayout();
        var moved = Stage.TranslatePoint(imagePoint, Scroller);
        Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset + moved.X - at.X);
        Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + moved.Y - at.Y);
        Redraw();
    }

    /// <summary>画像全体が表示欄に収まる大きさにする(小さい画像は拡大しない)。</summary>
    void FitZoom()
    {
        fit = true;
        var margin = Stage.Margin.Left + Stage.Margin.Right + 2;
        if (Current == null && !videoView || double.IsNaN(Stage.Width) || Scroller.ActualWidth <= margin || Scroller.ActualHeight <= margin) { Redraw(); return; }
        SetZoom(Math.Min(1, Math.Min((Scroller.ActualWidth - margin) / Stage.Width, (Scroller.ActualHeight - margin) / Stage.Height)));
    }

    void ZoomBy(double factor, Point? anchor = null)
    {
        fit = false;
        SetZoom(zoom * factor, anchor);
    }

    void ZoomIn_Click(object sender, RoutedEventArgs e) => ZoomBy(ZoomStep);
    void ZoomOut_Click(object sender, RoutedEventArgs e) => ZoomBy(1 / ZoomStep);
    void ZoomFit_Click(object sender, RoutedEventArgs e) => FitZoom();

    void ZoomActual_Click(object sender, RoutedEventArgs e)
    {
        fit = false;
        SetZoom(1);
    }

    /// <summary>Ctrl+ホイールでマウスの位置を中心に拡大縮小する(Ctrl なしは通常のスクロール)。</summary>
    void Scroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        ZoomBy(e.Delta > 0 ? ZoomStep : 1 / ZoomStep, e.GetPosition(Scroller));
    }

    // ホイールボタン(中ボタン)のドラッグで画像をつかんで動かす
    Point? panFrom;
    double panFromX, panFromY;

    void Scroller_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != System.Windows.Input.MouseButton.Middle) return;
        panFrom = e.GetPosition(Scroller);
        (panFromX, panFromY) = (Scroller.HorizontalOffset, Scroller.VerticalOffset);
        Scroller.CaptureMouse();
        Scroller.Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    void Scroller_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (panFrom is not { } from) return;
        var p = e.GetPosition(Scroller);
        Scroller.ScrollToHorizontalOffset(panFromX - (p.X - from.X));
        Scroller.ScrollToVerticalOffset(panFromY - (p.Y - from.Y));
    }

    void Scroller_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != System.Windows.Input.MouseButton.Middle || panFrom == null) return;
        panFrom = null;
        Scroller.ReleaseMouseCapture();
        Scroller.Cursor = null;
        e.Handled = true;
    }

    void Scroller_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (fit) FitZoom();
    }

    void Redraw()
    {
        Overlay.Children.Clear();
        if (Current is not { } s) return;
        var stroke = ScreenToImage(2.5); // ズームに関係なく画面上で同じ太さに見せる

        if (s.Crop is { } c) // トリミングの外側を暗くする
        {
            var shade = new SolidColorBrush(Color.FromArgb(140, 0, 0, 0));
            AddRect(new(0, 0, s.ImageWidth, c.Y), shade, null, 0);
            AddRect(new(0, c.Y + c.Height, s.ImageWidth, s.ImageHeight - c.Y - c.Height), shade, null, 0);
            AddRect(new(0, c.Y, c.X, c.Height), shade, null, 0);
            AddRect(new(c.X + c.Width, c.Y, s.ImageWidth - c.X - c.Width, c.Height), shade, null, 0);
        }
        for (var i = 0; i < s.Highlights.Count; i++)
        {
            var sel = i == selectedHighlight;
            var r = sel && preview != null && drag != Drag.New ? preview : s.Highlights[i];
            AddRect(r, null, sel ? Brushes.Orange : Brushes.Red, stroke);
            if (sel) // 右下のつまみ
            {
                var k = ScreenToImage(10);
                AddRect(new((int)(r.X + r.Width - k / 2), (int)(r.Y + r.Height - k / 2), (int)k, (int)k), Brushes.Orange, null, 0);
            }
        }
        if (drag == Drag.New && preview != null)
            AddRect(preview, null, ToolCrop.IsChecked == true ? Brushes.DodgerBlue : Brushes.Red, stroke, dashed: true);
    }

    void AddRect(PixelRect r, Brush? fill, Brush? stroke, double thickness, bool dashed = false)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        var rect = new Rectangle { Width = r.Width, Height = r.Height, Fill = fill, Stroke = stroke, StrokeThickness = thickness, IsHitTestVisible = false };
        if (dashed) rect.StrokeDashArray = [4, 2];
        Canvas.SetLeft(rect, r.X);
        Canvas.SetTop(rect, r.Y);
        Overlay.Children.Add(rect);
    }

    void Overlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Current is not { } s) return;
        Overlay.Focus();
        dragStart = e.GetPosition(Overlay);
        preview = null;
        if (ToolAdd.IsChecked == true || ToolCrop.IsChecked == true)
            drag = Drag.New;
        else
        {
            var tol = ScreenToImage(8);
            selectedHighlight = -1;
            drag = Drag.None;
            for (var i = s.Highlights.Count - 1; i >= 0; i--) // 手前(後から足した)ものを優先
            {
                var h = s.Highlights[i];
                if (Geometry.NearBottomRight(h, dragStart.X, dragStart.Y, tol)) { selectedHighlight = i; drag = Drag.Resize; break; }
                if (Geometry.Contains(h, dragStart.X, dragStart.Y)) { selectedHighlight = i; drag = Drag.Move; break; }
            }
            dragOrigin = selectedHighlight >= 0 ? s.Highlights[selectedHighlight] : null;
        }
        if (drag != Drag.None) Overlay.CaptureMouse();
        Redraw();
    }

    void Overlay_MouseMove(object sender, MouseEventArgs e)
    {
        if (drag == Drag.None || Current is not { } s) return;
        var p = e.GetPosition(Overlay);
        preview = drag switch
        {
            Drag.New => Geometry.FromPoints(dragStart.X, dragStart.Y, p.X, p.Y, s.ImageWidth, s.ImageHeight),
            Drag.Move => Geometry.Move(dragOrigin!, p.X - dragStart.X, p.Y - dragStart.Y, s.ImageWidth, s.ImageHeight),
            Drag.Resize => Geometry.ResizeBottomRight(dragOrigin!, p.X, p.Y, s.ImageWidth, s.ImageHeight),
            _ => null,
        };
        Redraw();
    }

    void Overlay_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (drag == Drag.None || Current is not { } s) return;
        Overlay.ReleaseMouseCapture();
        if (preview != null)
        {
            if (drag == Drag.New && Geometry.IsUsable(preview))
            {
                Checkpoint();
                if (ToolCrop.IsChecked == true) s.Crop = preview;
                else { s.Highlights.Add(preview); selectedHighlight = s.Highlights.Count - 1; }
            }
            else if (drag is Drag.Move or Drag.Resize && preview != dragOrigin)
            {
                Checkpoint();
                s.Highlights[selectedHighlight] = preview;
            }
        }
        drag = Drag.None;
        preview = null;
        Redraw();
    }

    /// <summary>ドラッグをやめる。ドラッグしている枠が消えたり、別のステップに替わったりする前に呼ぶ。</summary>
    void CancelDrag()
    {
        if (drag == Drag.None) return;
        drag = Drag.None;
        preview = null;
        Overlay.ReleaseMouseCapture();
    }

    void DeleteHighlight_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } s || selectedHighlight < 0 || selectedHighlight >= s.Highlights.Count) return;
        CancelDrag();
        Checkpoint();
        s.Highlights.RemoveAt(selectedHighlight);
        selectedHighlight = -1;
        Redraw();
    }

    void ClearCrop_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { Crop: not null } s) return;
        Checkpoint();
        s.Crop = null;
        Redraw();
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) { Save(); e.Handled = true; return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract or Key.D0 or Key.NumPad0)
        {
            if (e.Key is Key.D0 or Key.NumPad0) ZoomActual_Click(this, new());
            else ZoomBy(e.Key is Key.OemPlus or Key.Add ? ZoomStep : 1 / ZoomStep);
            e.Handled = true;
            return;
        }
        if (Keyboard.FocusedElement is TextBox) return; // 入力中の Ctrl+Z などは TextBox 自身に任せる
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control) { Undo(); e.Handled = true; return; }
        if (e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control) { Redo(); e.Handled = true; return; }
        if (e.Key == Key.Delete)
        {
            if (Steps.IsKeyboardFocusWithin) DeleteStep_Click(this, new()); // 一覧を選んでいればステップ、そうでなければ強調枠
            else DeleteHighlight_Click(this, new());
            e.Handled = true;
        }
        if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey is Key.Up or Key.Down)
        {
            Move(e.SystemKey == Key.Up ? -1 : 1);
            e.Handled = true;
        }
        if (Keyboard.Modifiers == ModifierKeys.None && TimelineKey(e)) e.Handled = true;
    }

    // ---- タイムラインのキー操作 ----

    SeekBar? touched; // 最後に触ったシークバー。Space と ←→ はこれに効く

    /// <summary>bar か、その下のボタンを触った。ボタンを押したあとの Space でまた押さないよう、フォーカスもシークバーへ移す。</summary>
    internal void Touch(SeekBar bar)
    {
        touched = bar;
        bar.Focus();
    }

    void TimelinePanel_Click(object sender, RoutedEventArgs e) => TouchByButton(TimeSlider);
    void ClipPanel_Click(object sender, RoutedEventArgs e) => TouchByButton(ClipSlider);

    /// <summary>キーで押したときは、続けて Tab で移れるようフォーカスを動かさない。</summary>
    void TouchByButton(SeekBar bar)
    {
        if (InputManager.Current.MostRecentInputDevice is KeyboardDevice) touched = bar;
        else Touch(bar);
    }

    /// <summary>Space は再生・停止、←→ は 1 コマずつ動かす。シークバーに触っていないか、キーを使う部品の上なら何もせず false。</summary>
    bool TimelineKey(KeyEventArgs e)
    {
        var key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key; // 日本語入力が ON のままでも効くように
        if (key is not (Key.Space or Key.Left or Key.Right) || touched == null) return false;
        if (Keyboard.FocusedElement is ComboBox or ComboBoxItem or MenuItem or ToggleButton or GridSplitter) return false;
        if (key == Key.Space && Keyboard.FocusedElement is ButtonBase) return false;
        var clip = touched == ClipSlider && ClipSlider.IsVisible;
        if (!clip && full == null) return false;
        if (key == Key.Space)
        {
            if (e.IsRepeat) return true;
            if (clip) Play_Click(this, new());
            else FullPlay_Click(this, new());
            return true;
        }
        var (bar, fps) = clip ? (ClipSlider, ClipFps) : (TimeSlider, RecordedFps(full!.File) ?? FrameRate.Default);
        if (!clip) SetFullPlaying(false);
        bar.Value = Geometry.StepFrame(bar.Value, key == Key.Right ? 1 : -1, fps, bar.Maximum);
        return true;
    }

    // ---- 動画 ----
    // メインの表示欄の Player は、動画のステップの再生(clipPlaying)と、録画モードの全編の表示(videoView)の両方に使う。
    // 全編の表示はシークバーを動かすか ▶ を押すと始まり、ステップを選ぶとそのステップの画像に戻る。

    readonly System.Windows.Threading.DispatcherTimer playTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    bool clipPlaying, videoView, fullPlaying, sliderQuiet;
    (int Width, int Height) fullSize;
    TimeSpan? rangeStart, rangeEnd;

    string FullPath(string relative) => System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, relative));

    void SetStageSize(int width, int height)
    {
        Stage.Width = Picture.Width = Overlay.Width = width;
        Stage.Height = Picture.Height = Overlay.Height = height;
    }

    /// <summary>動画のステップを、区間だけ再生する(ポスターの上に重ねる)。シークバーで区間の中を見ていれば、そこから。もう一度押すと、その場で止める。</summary>
    void Play_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { VideoFile: { } video } s) return;
        if (clipPlaying)
        {
            var at = Player.Position;
            StopClip();
            MoveClipSlider(at);
            SeekClip(s);
            return;
        }
        if (videoView) ShowStep(s); // 全編を見ていたら、そのステップの表示に戻してから
        var start = s.VideoStart ?? TimeSpan.Zero;
        if (clipSeeking && ClipTime > start && ClipTime < (s.VideoEnd ?? clipDuration) - OneFrame) start = ClipTime;
        clipSeeking = false; // シークバーで開いていたものは開き直す
        Player.Open(FullPath(video), start, s.VideoEnd, s.Speed, RecordedFps(video) is { } recorded ? s.FpsFor(recorded) : null);
        Player.Muted = s.HideAudio;
        Player.Visibility = Visibility.Visible;
        Player.Play();
        clipPlaying = true;
        ShowOverlays(KeyOverlay.StrokesFor(session, s), MouseOverlay.StrokesFor(session, s), s.Crop);
        PlayButton.Content = "■ 停止";
    }

    /// <summary>キー表示・マウス表示のチェック。記録が無ければ押せない。</summary>
    void ShowOverlayBoxes(Step s)
    {
        loading = true;
        SetBox(KeysBox, KeyOverlay.Recorded(session, s).Count > 0, s.HideKeys, "キー操作の記録がありません");
        SetBox(MouseBox, MouseOverlay.Recorded(session, s).Count > 0, s.HideMouse, "マウス操作の記録がありません");
        SetBox(AudioBox, HasAudio(s.VideoFile!), s.HideAudio, "音声の記録がありません");
        loading = false;
    }

    /// <summary>表示のチェック。記録が無ければ押せず、理由をツールチップに出す。</summary>
    static void SetBox(CheckBox box, bool recorded, bool hidden, string none)
    {
        box.IsChecked = recorded && !hidden;
        box.IsEnabled = recorded;
        ToolTipService.SetShowOnDisabled(box, true);
        box.ToolTip = recorded ? null : none;
    }

    void Keys_Click(object sender, RoutedEventArgs e) => SetOverlay(s => s.HideKeys = KeysBox.IsChecked != true);

    void Mouse_Click(object sender, RoutedEventArgs e) => SetOverlay(s => s.HideMouse = MouseBox.IsChecked != true);

    void Audio_Click(object sender, RoutedEventArgs e) => SetOverlay(s => s.HideAudio = AudioBox.IsChecked != true);

    readonly Dictionary<string, bool> audioFiles = [];

    /// <summary>動画(記録フォルダからの相対パス)に音が入っているか。ステップを選ぶたびに見るので覚えておく。</summary>
    bool HasAudio(string video)
    {
        if (!audioFiles.TryGetValue(video, out var has))
        {
            try { has = VideoClips.HasAudio(FullPath(video)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SharpGen.Runtime.SharpGenException) { has = false; } // 消された動画。再生しようとしたときに知らせる
            audioFiles[video] = has;
        }
        return has;
    }

    // 全編の表示での、キー表示・マウス表示のチェック。見え方だけを変え(保存しない)、そこから切り出した区間のステップの初期値になる
    bool fullHideKeys, fullHideMouse, fullHideAudio;

    void SetOverlay(Action<Step> change)
    {
        if (loading) return;
        if (videoView)
        {
            (fullHideKeys, fullHideMouse, fullHideAudio) = (KeysBox.IsChecked != true, MouseBox.IsChecked != true, AudioBox.IsChecked != true);
            Player.Muted = fullHideAudio;
            ShowFullOverlays();
            return;
        }
        if (Current is not { VideoFile: not null } s) return;
        Checkpoint();
        change(s);
        Player.Muted = s.HideAudio;
        if (clipPlaying) ShowOverlays(KeyOverlay.StrokesFor(session, s), MouseOverlay.StrokesFor(session, s), s.Crop);
    }

    /// <summary>再生中の動画にキーとマウスを重ねる。crop はトリミングの範囲(キーはその下の中央に出す。大きさもその高さで決まる)。</summary>
    void ShowOverlays(IReadOnlyList<KeyStroke> keys, IReadOnlyList<MouseStroke> mouse, PixelRect? crop)
    {
        KeysView.Chips = KeyOverlay.Chips(keys);
        var area = crop ?? new PixelRect(0, 0, (int)Stage.Width, (int)Stage.Height);
        Canvas.SetLeft(KeysView, area.X);
        Canvas.SetTop(KeysView, area.Y);
        (KeysView.Width, KeysView.Height) = (area.Width, area.Height);
        KeysLayer.Visibility = Visibility.Visible;
        MouseView.Marks = MouseOverlay.Marks(mouse);
        MouseView.Radius = MouseOverlay.Radius(area.Height);
        MouseView.Area = new Rect(area.X, area.Y, area.Width, area.Height);
        MouseView.Visibility = Visibility.Visible;
        StartPlayTimer();
    }

    void HideOverlays()
    {
        KeysView.Chips = [];
        KeysLayer.Visibility = Visibility.Collapsed;
        MouseView.Marks = [];
        MouseView.Visibility = Visibility.Collapsed;
    }

    /// <summary>動画のステップの速さを変える。再生中なら、その速さで区間の最初から再生し直す。</summary>
    void Speed_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || SpeedBox.SelectedIndex < 0 || Current is not { VideoFile: not null } s) return;
        var speed = PlaybackSpeed.Choices[SpeedBox.SelectedIndex];
        if (speed == s.Speed) return;
        var replay = clipPlaying;
        Checkpoint();
        s.VideoSpeed = speed == 1 ? null : speed;
        RefreshList(CurrentIndex); // 一覧の表示を変える(再生は止まる)
        if (replay) Play_Click(this, new());
    }

    /// <summary>動画のステップのフレームレートを変える(録画したとき以下)。再生中なら、そのフレームレートで区間の最初から再生し直す。</summary>
    void Fps_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || FpsBox.SelectedIndex < 0 || Current is not { VideoFile: { } video } s || RecordedFps(video) is not { } recorded) return;
        var fps = FrameRate.UpTo(recorded)[FpsBox.SelectedIndex];
        if (fps == s.FpsFor(recorded)) return;
        var replay = clipPlaying;
        Checkpoint();
        s.VideoFps = fps == recorded ? null : fps;
        if (replay) { StopClip(); Play_Click(this, new()); }
    }

    readonly Dictionary<string, int?> fileFps = [];

    /// <summary>動画(記録フォルダからの相対パス)を録ったときのフレームレート。読めなければ null。ステップを選ぶたびに見るので覚えておく。</summary>
    int? RecordedFps(string video)
    {
        if (!fileFps.TryGetValue(video, out var fps))
        {
            try { fps = VideoClips.FrameRate(FullPath(video)); }
            catch (Exception) { fps = null; } // 消された・壊れた動画。再生しようとしたときに知らせる
            fileFps[video] = fps;
        }
        return fps;
    }

    void StopClip()
    {
        if (!clipPlaying && !clipSeeking) return;
        clipPlaying = clipSeeking = false;
        Player.Close();
        Player.Visibility = Visibility.Collapsed;
        PlayButton.Content = "▶ 再生";
        HideOverlays();
    }

    void Player_Ended()
    {
        if (!videoView) { StopClip(); return; }
        MoveSlider(Player.Position);
        SetFullPlaying(false);
    }

    void Player_Failed(string message)
    {
        if (videoView) SetFullPlaying(false);
        else StopClip();
        MessageBox.Show(this, $"動画を表示できませんでした: {message}", "step_recorder", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    void StartPlayTimer()
    {
        if (playTimer.IsEnabled) return;
        playTimer.Tick += (_, _) => OnPlayTick();
        playTimer.Start();
    }

    void OnPlayTick()
    {
        if (fullPlaying) MoveSlider(Player.Position);
        if (clipPlaying && ClipSlider.IsVisible) MoveClipSlider(Player.Position);
        if (KeysLayer.IsVisible) KeysView.Time = MouseView.Time = Player.Position;
    }

    /// <summary>タイムラインに出している全編の動画。全編が無い記録なら null。</summary>
    FullVideo? full;

    /// <summary>タイムラインに出す全編を v にする(続けて記録した記録は全編が何本かある)。区間の指定は取り消す。</summary>
    void SelectFullVideo(FullVideo v)
    {
        if (v == full || !fullInfo.TryGetValue(v, out var info)) return;
        LeaveVideoView();
        full = v;
        TimelinePanel.Visibility = Visibility.Visible;
        MoveSlider(TimeSpan.Zero); // 前の全編の時刻が残っていると、短い全編に変えたときに丸められ、シークしたことになる
        TimeSlider.Maximum = info.Duration.TotalSeconds;
        fullSize = (info.Width, info.Height);
        TimeSlider.SetVideo(FullPath(v.File), info.Width, info.Height);
        TimeSlider.MinRange = 1.0 / (RecordedFps(v.File) ?? FrameRate.Default);
        ClearRange();
        loading = true;
        FullVideoBox.SelectedItem = FullVideoBox.Items.Cast<ComboBoxItem>().First(i => i.Tag == v);
        loading = false;
        UpdateTicks();
    }

    void FullVideo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!loading && FullVideoBox.SelectedItem is ComboBoxItem { Tag: FullVideo v }) SelectFullVideo(v);
    }

    /// <summary>表示欄に全編の動画を出す(ステップの画像と強調枠の編集は隠す)。</summary>
    void ShowVideoView()
    {
        if (videoView) return;
        StopClip();
        videoView = true;
        Picture.Visibility = Overlay.Visibility = SpeedBox.Visibility = FpsBox.Visibility = Visibility.Collapsed;
        SetStageSize(fullSize.Width, fullSize.Height);
        Player.Open(FullPath(full!.File), SliderTime); // 開くだけ。シークバーの位置で止まっている
        Player.Visibility = Visibility.Visible;
        KeysBox.Visibility = MouseBox.Visibility = AudioBox.Visibility = Visibility.Visible;
        loading = true;
        SetBox(KeysBox, full.Keys is { Count: > 0 }, fullHideKeys, "キー操作の記録がありません");
        SetBox(MouseBox, full.Mouse is { Count: > 0 }, fullHideMouse, "マウス操作の記録がありません");
        SetBox(AudioBox, HasAudio(full.File), fullHideAudio, "音声の記録がありません");
        Player.Muted = fullHideAudio;
        loading = false;
        ShowFullOverlays();
        if (fit) FitZoom();
    }

    /// <summary>全編では、記録したものをすべて重ねる(区間を選ぶ目安)。チェックを外したものは出さない。</summary>
    void ShowFullOverlays()
    {
        ShowOverlays(fullHideKeys ? [] : full!.Keys ?? [], fullHideMouse ? [] : full!.Mouse ?? [], null);
        KeysView.Time = MouseView.Time = SliderTime;
    }

    void LeaveVideoView()
    {
        if (!videoView) return;
        SetFullPlaying(false);
        videoView = false;
        Player.Close();
        Player.Visibility = Visibility.Collapsed;
        HideOverlays();
        Picture.Visibility = Overlay.Visibility = Visibility.Visible;
        ShowStage(Current);
        if (fit) FitZoom();
    }

    void SetFullPlaying(bool playing)
    {
        fullPlaying = playing;
        if (playing) { Player.Play(); StartPlayTimer(); }
        else if (videoView) Player.Pause();
        FullPlayButton.Content = playing ? "\uF8AE" : "\uF5B0"; // 塗りつぶしの一時停止・再生
        System.Windows.Automation.AutomationProperties.SetName(FullPlayButton, playing ? "一時停止" : "再生");
    }

    /// <summary>タイムラインの目印(ステップを撮った時刻)を付け直す。</summary>
    void UpdateTicks() =>
        TimeSlider.Markers = [.. session.Steps.Index().Where(x => x.Item.VideoTime != null && x.Item.TimelineVideo == full?.File)
            .Select(x => new SeekMarker(x.Item.VideoTime!.Value.TotalSeconds, x.Index + 1, x.Item.ScreenName, x.Item.Description, MarkerColor(x.Item)))];

    static readonly Color PlainMarker = Color.FromRgb(0x5B, 0x64, 0x72);

    /// <summary>クリックで撮ったステップは、動画に出るクリックの輪と同じボタンの色。</summary>
    static Color MarkerColor(Step s) =>
        s.Trigger == CaptureTrigger.Click && s.Operations.Find(o => o.Kind == OperationKind.Click)?.Button is { } button
            ? MouseOverlayDrawing.ColorOf(button switch { Core.MouseButton.Right => MouseAction.Right, Core.MouseButton.Middle => MouseAction.Middle, _ => MouseAction.Left })
            : PlainMarker;

    void TimeSlider_RangeChanged(double? start, double? end)
    {
        if (start is { } a) rangeStart = TimeOf(a);
        if (end is { } b) rangeEnd = TimeOf(b);
        ShowRange();
    }

    /// <summary>シークバーの値を時刻に戻す。TimeSpan.FromSeconds は端数を切り捨て、元の時刻よりわずかに前になることがある。</summary>
    static TimeSpan TimeOf(double seconds) => TimeSpan.FromTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));

    TimeSpan SliderTime => TimeOf(TimeSlider.Value);

    /// <summary>シークバーを動かす(全編の表示には切り替えない)。</summary>
    void MoveSlider(TimeSpan t)
    {
        sliderQuiet = true;
        TimeSlider.Value = t.TotalSeconds;
        sliderQuiet = false;
    }

    void TimeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        TimeLabel.Text = TimeText.Position(SliderTime);
        if (videoView) KeysView.Time = MouseView.Time = SliderTime; // 止まっていても、シークした時刻のものを出す
        if (!TimeSlider.IsMouseCaptureWithin) ShowPlayhead(); // ドラッグ中に動かすと、つまみがマウスから逃げる
        if (sliderQuiet) return;
        ShowVideoView();
        Player.Position = SliderTime;
    }

    // ---- タイムラインのズーム ----
    // シークバー自体の幅を広げて横にスクロールする。倍率 1 で全編が収まる

    const double MinVisibleSeconds = 1; // いちばん拡大したときに見える長さ
    double timeZoom = 1;

    /// <summary>シークバーの両端の、つまみの中心が届かない幅。</summary>
    double TrackInset() =>
        TimeSlider.Template.FindName("PART_Track", TimeSlider) is Track { Thumb: { } thumb } track
            ? track.TranslatePoint(new Point(), TimeSlider).X + thumb.ActualWidth / 2
            : 0;

    double PlayheadX() => Geometry.TrackX(TimeSlider.Value / Math.Max(TimeSlider.Maximum, double.Epsilon), TimeSlider.ActualWidth, TrackInset());

    /// <summary>倍率を変える。anchor(見えている範囲での X)の時刻は動かさない。省略時は現在位置、それが見えていなければ中央。</summary>
    void SetTimeZoom(double z, double? anchor = null)
    {
        var (offset, view, oldWidth) = (TimeScroller.HorizontalOffset, TimeScroller.ViewportWidth, TimeSlider.ActualWidth);
        var head = PlayheadX() - offset;
        var at = anchor ?? (head >= 0 && head <= view ? head : view / 2);
        timeZoom = Math.Clamp(z, 1, Math.Max(1, TimeSlider.Maximum / MinVisibleSeconds));
        ApplyTimeWidth();
        TimeScroller.UpdateLayout();
        TimeScroller.ScrollToHorizontalOffset(Geometry.ZoomScroll(offset, at, oldWidth, TimeSlider.ActualWidth, TrackInset()));
        TimeScroller.UpdateLayout(); // 続けて回されても、動かしたあとの位置から計算する
    }

    void ApplyTimeWidth() => TimeSlider.Width = timeZoom > 1 ? TimeScroller.ViewportWidth * timeZoom : double.NaN;

    void ShowPlayhead()
    {
        if (timeZoom <= 1) return;
        TimeScroller.ScrollToHorizontalOffset(Geometry.ScrollToShow(TimeScroller.HorizontalOffset, TimeScroller.ViewportWidth, PlayheadX()));
    }

    void TimeZoomIn_Click(object sender, RoutedEventArgs e) => SetTimeZoom(timeZoom * ZoomStep);
    void TimeZoomOut_Click(object sender, RoutedEventArgs e) => SetTimeZoom(timeZoom / ZoomStep);
    void TimeZoomFit_Click(object sender, RoutedEventArgs e) => SetTimeZoom(1);
    void TimeSlider_DragCompleted(object sender, DragCompletedEventArgs e) => ShowPlayhead();

    void TimeScroller_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) ApplyTimeWidth();
    }

    /// <summary>Ctrl+ホイールでマウスの位置の時刻を中心に拡大縮小、ホイールだけなら横にスクロールする。</summary>
    void TimeScroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (Keyboard.Modifiers == ModifierKeys.Control) SetTimeZoom(timeZoom * Math.Pow(ZoomStep, e.Delta / 120.0), e.GetPosition(TimeScroller).X);
        else TimeScroller.ScrollToHorizontalOffset(TimeScroller.HorizontalOffset - e.Delta);
    }

    void FullPlay_Click(object sender, RoutedEventArgs e)
    {
        ShowVideoView();
        if (!fullPlaying && TimeSlider.Value > TimeSlider.Maximum - 1.0 / (RecordedFps(full!.File) ?? FrameRate.Default)) TimeSlider.Value = 0; // 終わりまで見たら先頭から
        SetFullPlaying(!fullPlaying);
    }

    void AddFrame_Click(object sender, RoutedEventArgs e) => InsertFromVideo(CaptureTrigger.Manual, SliderTime, _ => { });

    void RangeStart_Click(object sender, RoutedEventArgs e) { rangeStart = SliderTime; ShowRange(); }
    void RangeEnd_Click(object sender, RoutedEventArgs e) { rangeEnd = SliderTime; ShowRange(); }

    void ShowRange()
    {
        RangeLabel.Text = $"{(rangeStart is { } a ? TimeText.Position(a) : "?")} 〜 {(rangeEnd is { } b ? TimeText.Position(b) : "?")}";
        TimeSlider.IsSelectionRangeEnabled = rangeStart < rangeEnd;
        if (rangeStart < rangeEnd) SetSelection(TimeSlider, rangeStart.Value, rangeEnd.Value);
    }

    void ClearRange()
    {
        (rangeStart, rangeEnd) = (null, null);
        RangeLabel.Text = "";
        TimeSlider.IsSelectionRangeEnabled = false;
    }

    static void SetSelection(SeekBar bar, TimeSpan start, TimeSpan end) => (bar.SelectionStart, bar.SelectionEnd) = (start.TotalSeconds, end.TotalSeconds);

    void AddRange_Click(object sender, RoutedEventArgs e)
    {
        if (rangeStart is not { } start || rangeEnd is not { } end || end <= start)
        {
            MessageBox.Show(this, "「区間の開始」と「区間の終了」で、開始より後に終了を指定してください。", "step_recorder", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!InsertFromVideo(CaptureTrigger.Video, start,
            st => (st.VideoFile, st.VideoStart, st.VideoEnd, st.CutStart, st.CutEnd, st.HideKeys, st.HideMouse, st.HideAudio) = (full!.File, start, end, start, end, fullHideKeys, fullHideMouse, fullHideAudio))) return;
        ClearRange();
    }

    /// <summary>全編の動画の time から作ったステップを、時刻の順の位置に入れる。画面名などは直前のステップに合わせる。フレームを取り出せなければ何もせず false。</summary>
    bool InsertFromVideo(CaptureTrigger trigger, TimeSpan time, Action<Step> setup)
    {
        if (SaveFrame(full!.File, time) is not var (file, image)) return false;
        Checkpoint();
        var rec = new Recording(session);
        var index = Recording.IndexByVideoTime(session.Steps, full!.File, time);
        var near = index > 0 ? session.Steps[index - 1] : session.Steps.FirstOrDefault();
        var st = rec.AddStep(trigger, near?.Window ?? new("", "", session.TargetName), file, image.PixelWidth, image.PixelHeight, DateTimeOffset.Now);
        st.ScreenName = near?.ScreenName ?? "";
        (st.VideoTime, st.TimelineVideo) = (time, full.File);
        setup(st);
        session.Steps.Remove(st);
        session.Steps.Insert(index, st);
        RefreshList(index);
        return true;
    }

    /// <summary>動画の time のフレームを images に保存し、そのファイル名と画像を返す。できなければ知らせて null(ステップを変える前に呼ぶ)。</summary>
    (string File, BitmapSource Image)? SaveFrame(string video, TimeSpan time)
    {
        // 消したステップの画像(閉じるまでは残っていて、元に戻せる)と名前がぶつからないよう時刻を付ける
        var file = $"images/{new Recording(session).NextId:D4}-{DateTime.Now:yyyyMMddHHmmssfff}.png";
        try
        {
            maybeUnused.Add(file);
            var image = VideoClips.Frame(FullPath(video), time);
            WindowCapture.SavePng(image, System.IO.Path.Combine(dir, file));
            return (file, image);
        }
        catch (Exception ex) // 壊れた動画・空きが無いなど。編集中の内容は失わせない
        {
            MessageBox.Show(this, $"動画からフレームを取り出せませんでした: {ex.Message}", "step_recorder", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
    }

    // ---- 動画のステップの区間 ----
    // シークバーは、録画ボタンの動画なら動画ファイル全体、全編から切り出したものなら切り出したときの区間(それより広げるなら全編から切り出し直す)。
    // 使う区間を枠で囲む。値はどちらも動画ファイルの時刻。動かすと表示欄にそのフレームを出す(clipSeeking)

    bool clipSeeking, clipQuiet;
    TimeSpan clipDuration;
    TimeSpan OneFrame => TimeSpan.FromSeconds(1.0 / ClipFps); // 区間はこれより短くできない

    /// <summary>全編から切り出した動画のステップか。</summary>
    bool IsFromFull(Step s) => session.FullVideo(s.VideoFile) != null;

    TimeSpan ClipTime => TimeOf(ClipSlider.Value);

    /// <summary>選んでいる動画のステップの、動画ファイルのフレームレート(コマ送りの単位)。</summary>
    int ClipFps => Current?.VideoFile is { } video ? RecordedFps(video) ?? FrameRate.Default : FrameRate.Default;

    void ShowClipBar(Step? s)
    {
        ClipPanel.Visibility = s?.VideoFile == null ? Visibility.Collapsed : Visibility.Visible;
        if (s?.VideoFile == null) return;
        var tools = new UIElement[] { ClipSlider, ClipTools, ClipTimeLabel };
        int width, height;
        try { (clipDuration, width, height) = VideoClips.Info(FullPath(s.VideoFile)); }
        catch (Exception) // 消された・壊れた動画。再生しようとしたときに知らせる
        {
            foreach (var t in tools) t.Visibility = Visibility.Collapsed;
            return;
        }
        foreach (var t in tools) t.Visibility = Visibility.Visible;
        clipQuiet = true; // Maximum を変えると値が丸められて ValueChanged が来る。MoveClipSlider で戻す
        ClipSlider.Minimum = 0; // 前のステップの範囲が残っていても、次の Maximum が丸められないように
        ClipSlider.Maximum = (IsFromFull(s) ? s.CutEnd ?? s.VideoEnd ?? clipDuration : clipDuration).TotalSeconds;
        ClipSlider.Minimum = IsFromFull(s) ? (s.CutStart ?? s.VideoStart ?? TimeSpan.Zero).TotalSeconds : 0;
        ClipSlider.SetVideo(FullPath(s.VideoFile), width, height);
        ClipSlider.MinRange = OneFrame.TotalSeconds;
        var mouse = session.FullVideo(s.VideoFile) is { } from ? from.Mouse : s.Mouse;
        ClipSlider.Markers = [.. (mouse ?? []).Where(m => !MouseOverlay.IsWheel(m.Action) && m.Time.TotalSeconds >= ClipSlider.Minimum && m.Time.TotalSeconds <= ClipSlider.Maximum)
            .Select(m => new SeekMarker(m.Time.TotalSeconds, 0, "", $"{ButtonName(m.Action)}クリック", MouseOverlayDrawing.ColorOf(m.Action)))];
        MoveClipSlider(s.VideoStart ?? TimeSpan.Zero);
        ShowClipRange(s);
    }

    static string ButtonName(MouseAction button) => button switch
    {
        MouseAction.Left => "左", MouseAction.Right => "右", MouseAction.Middle => "中", MouseAction.Back => "戻るボタンの", _ => "進むボタンの",
    };

    /// <summary>シークバーの区間と表示を合わせる。</summary>
    void ShowClipRange(Step s)
    {
        var (start, end) = (s.VideoStart ?? TimeSpan.Zero, s.VideoEnd ?? clipDuration);
        SetSelection(ClipSlider, start, end);
        ClipRangeLabel.Text = $"使う区間 {TimeText.Position(start)} 〜 {TimeText.Position(end)}";
    }

    /// <summary>シークバーを動かす(表示欄は変えない)。</summary>
    void MoveClipSlider(TimeSpan t)
    {
        clipQuiet = true;
        ClipSlider.Value = t.TotalSeconds;
        clipQuiet = false;
    }

    void ClipSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        ClipTimeLabel.Text = TimeText.Position(ClipTime);
        if (clipQuiet || Current is not { VideoFile: not null } s) return;
        LeaveVideoView(); // 全編の表示と同じ Player を使う
        if (clipPlaying) StopClip(); // 再生中に動かしたら止めて、動かした所を出す
        SeekClip(s);
    }

    /// <summary>表示欄に、シークバーの位置のフレームを出す。</summary>
    void SeekClip(Step s)
    {
        if (!clipSeeking)
        {
            Player.Open(FullPath(s.VideoFile!), ClipTime);
            Player.Visibility = Visibility.Visible;
            clipSeeking = true;
            ShowOverlays(KeyOverlay.StrokesFor(session, s), MouseOverlay.StrokesFor(session, s), s.Crop);
        }
        else Player.Position = ClipTime;
        KeysView.Time = MouseView.Time = ClipTime;
    }

    void ClipStart_Click(object sender, RoutedEventArgs e) => SetClipRange(ClipTime, null);
    void ClipEnd_Click(object sender, RoutedEventArgs e) => SetClipRange(null, ClipTime);

    void ClipSlider_RangeChanged(double? start, double? end)
    {
        SetClipRange(start is { } a ? TimeOf(a) : null, end is { } b ? TimeOf(b) : null);
        if (Current is { VideoFile: not null } s) ShowClipRange(s); // 変えられなかったときは、動かした端を戻す
    }

    /// <summary>区間の開始か終了を変える。端なら null(最初から・最後まで)。開始を変えたらポスターもそのフレームにする。</summary>
    void SetClipRange(TimeSpan? newStart, TimeSpan? newEnd)
    {
        if (Current is not { VideoFile: not null } s) return;
        var (start, end) = (newStart ?? s.VideoStart ?? TimeSpan.Zero, newEnd ?? s.VideoEnd ?? clipDuration);
        if (end - start < OneFrame - TimeSpan.FromMilliseconds(1)) // 秒との変換の端数は許す
        {
            MessageBox.Show(this, "開始より後に終了が来るようにしてください。", "step_recorder", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        // 開始を変えたら、ポスターは区間の最初のフレームにする
        var poster = newStart == null ? null : SaveFrame(s.VideoFile!, start);
        if (newStart != null && poster == null) return;
        Checkpoint();
        if (IsFromFull(s)) (s.CutStart, s.CutEnd) = (s.CutStart ?? s.VideoStart ?? TimeSpan.Zero, s.CutEnd ?? s.VideoEnd ?? clipDuration); // 前のバージョンで切り出したもの
        s.VideoStart = start < OneFrame ? null : start;
        s.VideoEnd = clipDuration - end < OneFrame ? null : end;
        if (poster is { } p) SetPoster(s, p.File);
        if (IsFromFull(s)) s.VideoTime = start; // タイムラインの目印と、選んだときに飛ぶ位置
        RefreshList(CurrentIndex);
        ShowClipRange(s); // 一覧の行(record)が前と同じ値だと選び直しにならず、ShowStep が呼ばれない
    }

    /// <summary>今の位置で2つのステップに分け、後ろを選ぶ。</summary>
    void ClipSplit_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { VideoFile: not null } s) return;
        var at = ClipTime;
        if (at - (s.VideoStart ?? TimeSpan.Zero) < OneFrame || (s.VideoEnd ?? clipDuration) - at < OneFrame)
        {
            MessageBox.Show(this, "使う区間(枠の中)で、分ける位置を選んでください。", "step_recorder", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (SaveFrame(s.VideoFile!, at) is not var (poster, _)) return;
        Checkpoint();
        var i = CurrentIndex;
        var after = Recording.SplitVideo(s, at, new Recording(session).NextId);
        SetPoster(after, poster);
        if (IsFromFull(s)) after.VideoTime = at;
        session.Steps.Insert(i + 1, after);
        RefreshList(i + 1);
    }

    /// <summary>ポスターを file に替える(前のものは、使われていなければ閉じるときに消す)。</summary>
    void SetPoster(Step s, string file)
    {
        maybeUnused.Add(s.ImageFile);
        s.ImageFile = file;
    }

    /// <summary>ステップ一覧の幅を覚える。覚えられなくても編集には差し支えないので黙って続ける。</summary>
    void Splitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        var ratio = StepListColumn.ActualWidth / (StepListColumn.ActualWidth + EditColumn.ActualWidth);
        try { Settings.Update(Settings.DefaultPath, s => s.StepListRatio = ratio); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>選んだらすぐ覚える(書き出さずに閉じても、次はその形式)。</summary>
    void ClipFormat_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        try { Settings.Update(Settings.DefaultPath, s => s.ClipFormat = (ClipFormat)ClipFormatBox.SelectedIndex); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 覚えられなくても、編集中の内容は失わせない
            MessageBox.Show(this, $"動画の形式を覚えられませんでした: {ex.Message}", "step_recorder", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void ExportMenuButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = ExportMenuButton.ContextMenu!;
        menu.PlacementTarget = ExportMenuButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    void ExportFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "書き出すフォルダ", InitialDirectory = System.IO.Path.GetDirectoryName(dir) };
        if (dialog.ShowDialog(this) != true) return;
        var outDir = dialog.FolderName;
        if (Export.IsRecording(outDir))
        {
            MessageBox.Show(this, "そのフォルダには記録が入っています。上書きして元の画像を失わないよう、別のフォルダを選んでください。", "step_recorder", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        bool again;
        try { again = Export.IsDistribution(outDir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"書き出せませんでした: {ex.Message}", "step_recorder", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (File.Exists(System.IO.Path.Combine(outDir, Export.HtmlFile)) && MessageBox.Show(this, $"そのフォルダには {Export.HtmlFile} があります。上書きしますか?"
                + (again ? "\n前に書き出した画像・動画のうち、今回使わないものは消します。" : ""),
                "step_recorder", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        ExportForDistribution(System.IO.Path.Combine(outDir, Export.HtmlFile),
            (snapshot, mode, format, makeClip) => Export.ExportForDistribution(snapshot, dir, outDir, mode, format, makeClip));
    }

    void ExportSingle_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "HTML 1 ファイルに書き出す", Filter = "HTML ファイル|*.html",
            FileName = $"{System.IO.Path.GetFileName(dir)}.html", InitialDirectory = System.IO.Path.GetDirectoryName(dir),
        };
        if (dialog.ShowDialog(this) != true) return;
        var html = dialog.FileName;
        ExportForDistribution(html, (snapshot, mode, format, makeClip) => Export.ExportSingleHtml(snapshot, dir, html, mode, format, makeClip));
    }

    /// <summary>配布用の書き出し。write で書き出し、終わったら html を開く。</summary>
    async void ExportForDistribution(string html, Action<Session, GroupMode, ClipFormat, Action<Step, string, string?>> write)
    {
        var (format, mode) = ((ClipFormat)ClipFormatBox.SelectedIndex, (GroupMode)Group.SelectedIndex);

        // 動画はフレームを1枚ずつ取り出して作り直すので時間がかかる。裏で動かし、進み具合を出す
        var snapshot = SessionStore.Clone(session);
        var total = Export.Sections(snapshot, mode).SelectMany(sec => sec.Steps).Count(st => st.VideoFile != null);
        var progress = new ProgressWindow("配布用に書き出し中", "書き出しています...", this);
        var done = 0;
        void Report(double clip) => progress.Report($"動画を作っています({done + 1} / {total} 本目)", (done + clip) / total);
        IsEnabled = false;
        progress.Show();
        try
        {
            await Task.Run(() => write(snapshot, mode, format, (st, clip, poster) =>
            {
                VideoClips.ExportClip(dir, st, format, clip, poster, KeyOverlay.StrokesFor(snapshot, st), MouseOverlay.StrokesFor(snapshot, st), Report);
                done++;
            }));
        }
        catch (Exception ex) // 壊れた動画では Media Foundation などの例外も来る。編集中の内容は失わせない
        {
            MessageBox.Show(this, $"書き出せませんでした: {ex.Message}", "step_recorder", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        finally
        {
            progress.Finish();
            IsEnabled = true;
            Activate();
        }
        OpenInShell(html);
    }

    // ---- 表示欄を別ウインドウに出す ----

    Window? popup;

    void PopOut_Click(object sender, RoutedEventArgs e)
    {
        if (popup != null) { popup.Close(); return; } // 出ていればここへ戻す
        var back = new Button { Content = "表示欄をここに戻す", Padding = new Thickness(12, 4, 12, 4), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        back.Click += (_, _) => popup?.Close();
        PreviewSlot.Content = back; // 先に外してから別ウインドウに入れる(1つの部品は1か所にしか置けない)
        popup = new Window
        {
            Title = $"step_recorder プレビュー — {System.IO.Path.GetFileName(dir)}",
            Owner = this,
            Width = 1100, Height = 750,
            FontFamily = FontFamily, FontSize = FontSize,
            Content = PreviewBorder,
        };
        popup.PreviewKeyDown += Popup_PreviewKeyDown;
        popup.PreviewKeyDown += Window_PreviewKeyDown; // Ctrl+Z やズームのキーも効くように
        popup.Closed += (_, _) =>
        {
            SetBareFrame(false); // 全画面のまま閉じても、戻した表示欄は元の見た目にする
            popup!.Content = null;
            PreviewSlot.Content = PreviewBorder;
            popup = null;
            PopOutButton.Content = "別ウインドウで表示";
        };
        popup.Show();
        PopOutButton.Content = "表示欄を戻す";
    }

    /// <summary>別ウインドウは F か F11 で、そのウインドウがある画面いっぱいに出す。F・F11・Esc で戻す。</summary>
    void Popup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (popup is not { } w || Keyboard.Modifiers != ModifierKeys.None) return;
        var full = w.WindowStyle == WindowStyle.None;
        if (e.Key is not (Key.F or Key.F11) && !(full && e.Key == Key.Escape)) return;
        e.Handled = true;
        if (full)
        {
            w.WindowStyle = WindowStyle.SingleBorderWindow;
            w.ResizeMode = ResizeMode.CanResize;
            w.WindowState = popupState;
            SetBareFrame(false);
            return;
        }
        SetBareFrame(true);
        popupState = w.WindowState;
        w.WindowState = WindowState.Normal; // 最大化したまま枠を消すと、タスクバーの分が空いたままになる
        w.WindowStyle = WindowStyle.None;
        w.ResizeMode = ResizeMode.NoResize; // リサイズできるままだと、その枠の分(7px)だけ画面からはみ出す
        w.WindowState = WindowState.Maximized; // 枠が無ければ、タスクバーも覆って画面いっぱいになる
    }

    WindowState popupState; // 全画面にする前の状態(戻すときに使う)

    /// <summary>全画面のときは表示欄の枠・余白・淡い背景を消し、絵の外を黒にする(白い帯が残らないように)。</summary>
    void SetBareFrame(bool bare)
    {
        PreviewBorder.BorderThickness = new Thickness(bare ? 0 : 1);
        PreviewBorder.Background = bare ? Brushes.Black : new SolidColorBrush(Color.FromRgb(0xf4, 0xf4, 0xf4));
        Stage.Margin = new Thickness(bare ? 0 : 4);
    }

    // ---- 保存 ----

    void Group_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        MarkDirty();
        RefreshList(CurrentIndex, regrouped: true);
    }

    void MarkDirty() => dirty = true;

    // ---- 元に戻す・やり直す ----

    /// <summary>変更する直前に呼ぶ。今の状態を履歴に控える。</summary>
    void Checkpoint()
    {
        history.Push(session);
        dirty = true;
        UpdateHistoryButtons();
    }

    void Undo() => Restore(history.Undo(session));
    void Redo() => Restore(history.Redo(session));

    void Restore(Session? state)
    {
        if (state == null) return;
        var i = CurrentIndex;
        session.Steps = state.Steps;
        dirty = true;
        textCheckpointed = false;
        UpdateHistoryButtons();
        RefreshList(i);
    }

    void UpdateHistoryButtons() => (UndoButton.IsEnabled, RedoButton.IsEnabled) = (history.CanUndo, history.CanRedo);

    void Undo_Click(object sender, RoutedEventArgs e) => Undo();
    void Redo_Click(object sender, RoutedEventArgs e) => Redo();

    bool Save()
    {
        // session.json だけ書けて HTML で失敗することもあるので、どちらの記録が使うファイルも残す
        savedFiles.UnionWith(FilesOf(session));
        try
        {
            Export.SaveAll(session, dir, (GroupMode)Group.SelectedIndex);
            savedFiles = FilesOf(session);
            dirty = false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"保存できませんでした: {ex.Message}", "step_recorder", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    /// <summary>s が使っているファイル。</summary>
    static HashSet<string> FilesOf(Session s) =>
        [.. s.Steps.SelectMany(st => new[] { st.ImageFile, st.VideoFile }).Concat(s.Videos.Select(v => v.File)).OfType<string>()];

    /// <summary>保存した記録が使っていないファイルを消す。保存したあとでも元に戻せるよう、閉じるまでは消さない。</summary>
    void DeleteUnused()
    {
        foreach (var f in maybeUnused.Distinct().Where(f => f != "" && !savedFiles.Contains(f)))
            try { File.Delete(FullPath(f)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // 残っても記録には差し支えない
    }

    void Save_Click(object sender, RoutedEventArgs e) => Save();

    void OpenHtml_Click(object sender, RoutedEventArgs e)
    {
        // 記録中に落ちた記録では、session.json だけが新しい
        var (html, json) = (System.IO.Path.Combine(dir, Export.HtmlFile), System.IO.Path.Combine(dir, SessionStore.FileName));
        if ((dirty || !File.Exists(html) || File.GetLastWriteTimeUtc(html) < File.GetLastWriteTimeUtc(json)) && !Save()) return;
        OpenInShell(html);
    }

    /// <summary>「続けて記録」で閉じたか。開いた側が開始画面を続けて記録の状態で出す。</summary>
    internal bool ContinueRequested { get; private set; }

    /// <summary>保存して閉じる(保存できなければ閉じない)。続きは開始画面で対象を選び直して記録する。</summary>
    void Continue_Click(object sender, RoutedEventArgs e)
    {
        if (dirty && !Save()) return;
        ContinueRequested = true;
        Close();
    }

    void OpenFolder_Click(object sender, RoutedEventArgs e) => OpenInShell(dir);

    /// <summary>既定のアプリで開く。保存先が外れているなどで開けなければ知らせる。</summary>
    void OpenInShell(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, $"開けませんでした: {ex.Message}\n{path}", "step_recorder", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    string? ISessionGuard.HoldSession() => dirty ? "保存していない編集があります" : null;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (dirty)
        {
            var r = MessageBox.Show(this, "変更を保存しますか?", "step_recorder", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel || (r == MessageBoxResult.Yes && !Save())) e.Cancel = true;
        }
        if (!e.Cancel) RememberPlacement();
        base.OnClosing(e);
    }

    int[]? savedBounds;

    /// <summary>位置と大きさを覚える。ウィンドウがあるうち(閉じる前)に呼ぶ。覚えられなくても閉じるのは止めない。</summary>
    void RememberPlacement()
    {
        if (SavedPlacement.Capture(this) is not { } bounds) return;
        try
        {
            Settings.Update(Settings.DefaultPath, s =>
            {
                s.EditorBounds = bounds;
                s.EditorMaximized = WindowState == WindowState.Maximized;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    protected override void OnClosed(EventArgs e)
    {
        playTimer.Stop();
        Player.Close();
        TimeSlider.CloseVideo();
        ClipSlider.CloseVideo(); // 開いたままだと、使わない動画を消せない
        DeleteUnused();
        base.OnClosed(e);
    }
}
