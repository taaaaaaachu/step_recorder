using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using StepRecorder.Core;

namespace StepRecorder.App.Tests;

/// <summary>編集画面を同じプロセスで画面の外に開き、中の状態まで確かめる。</summary>
public class EditorWindowTests
{
    static void Pump(int ms = 200)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    static FieldInfo Field(string name) => typeof(EditorWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
    static T El<T>(EditorWindow w, string name) where T : class => (T)w.FindName(name);

    static Session Make(string dir, int count)
    {
        var rec = new Recording(new Session { TargetName = "Demo", CreatedAt = DateTimeOffset.Now });
        for (var i = 0; i < count; i++)
        {
            var file = rec.NextImageFile;
            WindowCapture.SavePng(BitmapSource.Create(200, 100, 96, 96, PixelFormats.Bgr32, null, new byte[200 * 100 * 4], 800), Path.Combine(dir, file));
            rec.AddStep(CaptureTrigger.Manual, new($"画面{i / 10}", "W", "Demo"), file, 200, 100, DateTimeOffset.Now).Highlights.Add(new(20, 20, 60, 40));
        }
        return rec.Session;
    }

    static void With(string dir, Session session, Action<EditorWindow> test)
    {
        var w = new EditorWindow(session, dir, GroupMode.Sequence) { ShowActivated = false, ShowInTaskbar = false, WindowState = WindowState.Normal };
        w.Show();
        w.Left = -20000;
        Pump(500);
        test(w);
        Mouse.Capture(null);
        Field("dirty").SetValue(w, false);
        w.Close();
    }

    static void InDir(Action<string> test)
    {
        var dir = Path.Combine(Path.GetTempPath(), "sr-window-" + Guid.NewGuid());
        WpfThread.Run(() => test(dir));
        Directory.Delete(dir, true);
    }

    [DesktopFact]
    public void 説明を直した直後に枠を描き始めても取り消されない() => InDir(KeepsStateAfterTextEdit);

    [DesktopFact]
    public void まとめ方を変えても_選んだステップが見える() => InDir(ShowsSelectionAfterRegrouping);

    [DesktopFact]
    public void 全編の表示から抜けると_ステップの表示に戻る() => InDir(ReturnsFromFullVideo);

    [DesktopFact]
    public void 動画のステップだけ_サムネイルに再生マークが付く() => InDir(MarksVideoSteps);

    [DesktopTheory]
    [InlineData(0)]
    [InlineData(60)]
    [InlineData(-1)]
    public void 壊れた画像があっても開ける(int length) => InDir(dir => OpensWithBrokenImage(dir, length));

    static void MarksVideoSteps(string dir)
    {
        var session = Make(dir, 2);
        session.Steps[1].VideoFile = "clip.mp4";
        With(dir, session, w =>
        {
            var list = El<ListBox>(w, "Steps");
            FrameworkElement Mark(int i) => Named((DependencyObject)list.ItemContainerGenerator.ContainerFromIndex(i), "PlayMark")!;
            Assert.False(Mark(0).IsVisible);
            Assert.True(Mark(1).IsVisible);
            var thumb = (FrameworkElement)VisualTreeHelper.GetParent(Mark(1));
            Assert.InRange(Mark(1).TranslatePoint(new(18, 18), thumb).X, thumb.ActualWidth / 2 - 1, thumb.ActualWidth / 2 + 1);
        });
    }

    static FrameworkElement? Named(DependencyObject parent, string name)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement e && e.Name == name) return e;
            if (Named(child, name) is { } found) return found;
        }
        return null;
    }

    /// <summary>説明を直した直後に枠を描き始めても取り消されず、選んだ枠も外れない。</summary>
    static void KeepsStateAfterTextEdit(string dir) => With(dir, Make(dir, 3), w =>
    {
        void Edit(string text) { El<TextBox>(w, "Description").Focus(); El<TextBox>(w, "Description").Text = text; Pump(); }
        El<RadioButton>(w, "ToolAdd").IsChecked = true;
        Edit("直した");
        El<Canvas>(w, "Overlay").RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent });
        Assert.Equal("New", Field("drag").GetValue(w)!.ToString());
        Assert.Contains("Summary = 直した", El<ListBox>(w, "Steps").Items[0].ToString());
        Mouse.Capture(null);
        Field("selectedHighlight").SetValue(w, 0);
        Edit("もう一度");
        El<TextBox>(w, "ScreenName").Focus();
        Assert.Equal(0, Field("selectedHighlight").GetValue(w));
        Assert.Contains("Summary = もう一度", El<ListBox>(w, "Steps").Items[0].ToString());
        El<ListBox>(w, "Steps").SelectedIndex = 1; // 選び直せば、選んだステップの表示になる
        Assert.Equal(-1, Field("selectedHighlight").GetValue(w));
    });

    static void ShowsSelectionAfterRegrouping(string dir) => With(dir, Make(dir, 80), w =>
    {
        var (list, group) = (El<ListBox>(w, "Steps"), El<ComboBox>(w, "Group"));
        list.SelectedIndex = 40;
        list.ScrollIntoView(list.SelectedItem);
        Pump();
        for (var i = 0; i < 2; i++)
        {
            group.SelectedIndex = 1 - group.SelectedIndex;
            Pump();
            var row = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem));
            var y = row.TranslatePoint(new(), list).Y;
            Assert.True(y >= -1 && y + row.ActualHeight <= list.ActualHeight + 1, $"選んだステップが見えない: {y}");
        }
    });

    /// <summary>全編の表示から抜けると、表示欄の大きさとボタンがステップのものに戻る。終わりまで見た全編は、先頭から再生し直す。</summary>
    static void ReturnsFromFullVideo(string dir)
    {
        var session = Make(dir, 2);
        foreach (var file in new[] { "video.mp4", "video-2.mp4" })
        {
            Task.Run(() => VideoRecorder.Encode(Path.Combine(dir, file), 640, 480, Enumerable.Range(0, 45).Select(i => (Nv12.FromBgra(new byte[640 * 480 * 4], 640, 480), TimeSpan.FromSeconds(i / 15.0))))).GetAwaiter().GetResult();
            session.Videos.Add(new() { File = file });
        }
        With(dir, session, w =>
        {
            var (slider, stage) = (El<Slider>(w, "TimeSlider"), El<FrameworkElement>(w, "Stage"));
            Assert.Equal(200, stage.Width);
            slider.Value = 1;
            Pump();
            Assert.Equal((640.0, Visibility.Visible), (stage.Width, El<CheckBox>(w, "KeysBox").Visibility));
            El<ComboBox>(w, "FullVideoBox").SelectedIndex = 1;
            Pump();
            Assert.Equal((200.0, Visibility.Collapsed, Visibility.Visible), (stage.Width, El<CheckBox>(w, "KeysBox").Visibility, El<Image>(w, "Picture").Visibility));

            slider.Value = slider.Maximum;
            Pump();
            El<Button>(w, "FullPlayButton").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Pump(600);
            Assert.Equal(true, Field("fullPlaying").GetValue(w));
            Assert.InRange(slider.Value, 0.1, 2);
        });
    }

    [DesktopFact]
    public void シークバーの目印に吸い付き_端をつかんで区間を変えられる() => InDir(UsesSeekBars);

    static void UsesSeekBars(string dir)
    {
        var session = Make(dir, 4);
        Task.Run(() => VideoRecorder.Encode(Path.Combine(dir, "video.mp4"), 640, 480, Enumerable.Range(0, 150).Select(i => (Nv12.FromBgra(new byte[640 * 480 * 4], 640, 480), TimeSpan.FromSeconds(i / 15.0))))).GetAwaiter().GetResult();
        session.Videos.Add(new() { File = "video.mp4", Mouse = [new(TimeSpan.FromSeconds(3), 5, 5, StepRecorder.Core.MouseAction.Right)] });
        foreach (var (i, at) in new[] { (0, 8.0), (1, 2.0), (2, 5.0) }) (session.Steps[i].VideoTime, session.Steps[i].TimelineVideo) = (TimeSpan.FromSeconds(at), "video.mp4");
        With(dir, session, w =>
        {
            var (bar, clip, list) = (El<SeekBar>(w, "TimeSlider"), El<SeekBar>(w, "ClipSlider"), El<ListBox>(w, "Steps"));
            void Drag(SeekBar b, double from, double to, double grab)
            {
                var y = SeekBar.BandTop + SeekBar.BandHeight / 2;
                b.Press(new(b.X(from) + grab, y));
                b.MoveTo(new(b.X(to) + grab, y));
                b.Release();
                b.HideBubble();
                Pump();
            }
            Assert.Equal([2, 3, 1], bar.Markers.Select(m => m.Number)); // 時刻の順
            list.SelectedIndex = 2;
            Pump();
            Assert.Equal((5.0, 3), (bar.Value, bar.SelectedMarker));
            bar.Press(new(bar.X(2) + 3, 40));
            bar.Release();
            bar.HideBubble();
            Pump();
            Assert.Equal((2.0, 2), (bar.Value, list.SelectedIndex)); // シークだけで、選んでいるステップは変えない

            // 全編の区間は、2 つそろうと端をつかめる
            void Press(string text) => Buttons(w).First(b => b.Content as string == text).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            bar.Value = 2.5;
            Press("区間の開始");
            Assert.False(bar.IsSelectionRangeEnabled);
            bar.Value = 7;
            Press("区間の終了");
            Assert.True(bar.IsSelectionRangeEnabled);
            Drag(bar, 7, 6, 4);
            Assert.Equal("0:02.5 〜 0:06.0", El<TextBlock>(w, "RangeLabel").Text);
            Press("区間を動画ステップに追加");
            Pump(500);
            Assert.False(bar.IsSelectionRangeEnabled);

            // 足した動画のステップの区間を縮める。元に戻せる
            Assert.Equal((2.5, 6.0), (Math.Round(clip.Minimum, 3), Math.Round(clip.Maximum, 3)));
            Assert.Equal([3.0], clip.Markers.Select(m => m.Time));
            Drag(clip, 6, 5, 4);
            Assert.Equal(5, session.Steps[list.SelectedIndex].VideoEnd!.Value.TotalSeconds, 1);
            Assert.Equal(5, clip.SelectionEnd, 1);
            typeof(EditorWindow).GetMethod("Undo", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, null);
            Pump();
            Assert.Equal(6, clip.SelectionEnd, 1);
        });
    }

    [DesktopFact]
    public void スペースと左右キーは_最後に触ったシークバーに効く() => InDir(dir =>
    {
        var session = Make(dir, 2);
        Task.Run(() => VideoRecorder.Encode(Path.Combine(dir, "video.mp4"), 640, 480, Enumerable.Range(0, 150).Select(i => (Nv12.FromBgra(new byte[640 * 480 * 4], 640, 480), TimeSpan.FromSeconds(i / 15.0))))).GetAwaiter().GetResult();
        session.Videos.Add(new() { File = "video.mp4" });
        var step = session.Steps[1];
        (step.VideoFile, step.VideoStart, step.VideoEnd, step.CutStart, step.CutEnd) = ("video.mp4", TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(8));
        With(dir, session, w =>
        {
            var (all, clip, list) = (El<SeekBar>(w, "TimeSlider"), El<SeekBar>(w, "ClipSlider"), El<ListBox>(w, "Steps"));
            bool Is(string name) => (bool)Field(name).GetValue(w)!;
            bool Key(System.Windows.Input.Key key)
            {
                var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                w.RaiseEvent(e);
                Pump();
                return e.Handled;
            }
            void Press(string text) { Buttons(w).First(b => b.Content as string == text).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(); }

            list.SelectedIndex = 1;
            Pump();
            Assert.False(Key(System.Windows.Input.Key.Space)); // まだ触っていない
            Assert.Equal((false, false), (Is("clipPlaying"), Is("fullPlaying")));

            w.Touch(clip);
            clip.Value = 4;
            var before = all.Value;
            Assert.True(Key(System.Windows.Input.Key.Right));
            Assert.Equal((61 / 15.0, before), (Math.Round(clip.Value * 15) / 15, all.Value));
            Key(System.Windows.Input.Key.Space); // 見ている所から
            Assert.Equal((true, false), (Is("clipPlaying"), Is("fullPlaying")));
            for (var i = 0; i < 50 && clip.Value < 4.3; i++) Pump(100);
            Key(System.Windows.Input.Key.Space); // その場で止まる
            Assert.Equal((false, true), (Is("clipPlaying"), Is("clipSeeking")));
            Assert.InRange(clip.Value, 4.3, 7.9);
            var stopped = clip.Value;
            Key(System.Windows.Input.Key.Left);
            Assert.InRange(clip.Value, stopped - 0.14, stopped - 0.001);

            Press("区間の開始"); // 全編の側のボタンを押したら、全編に効く
            Key(System.Windows.Input.Key.Space);
            Assert.Equal((false, true), (Is("clipPlaying"), Is("fullPlaying")));
            Key(System.Windows.Input.Key.Right);
            Assert.False(Is("fullPlaying"));

            w.Touch(clip);
            Press("開始位置"); // 区間を変えて一覧を作り直しても、動画のステップに効いたまま
            Key(System.Windows.Input.Key.Space);
            Assert.Equal((true, false), (Is("clipPlaying"), Is("fullPlaying")));
            list.SelectedIndex = 0; // 動画でないステップなら、全編に効く
            Pump();
            Key(System.Windows.Input.Key.Space);
            Assert.Equal((false, true), (Is("clipPlaying"), Is("fullPlaying")));
        });
    });

    [DesktopFact]
    public void 動画のステップのタイムラインを拡大縮小できる() => InDir(dir =>
    {
        var session = Make(dir, 3);
        Task.Run(() => VideoRecorder.Encode(Path.Combine(dir, "video.mp4"), 640, 480, Enumerable.Range(0, 150).Select(i => (Nv12.FromBgra(new byte[640 * 480 * 4], 640, 480), TimeSpan.FromSeconds(i / 15.0))))).GetAwaiter().GetResult();
        session.Videos.Add(new() { File = "video.mp4" });
        foreach (var (s, a, b) in new[] { (session.Steps[0], 4.0, 8.0), (session.Steps[1], 1.0, 3.0) }) // 0 秒から始まらない区間
            (s.VideoFile, s.VideoStart, s.VideoEnd, s.CutStart, s.CutEnd) = ("video.mp4", TimeSpan.FromSeconds(a), TimeSpan.FromSeconds(b), TimeSpan.FromSeconds(a), TimeSpan.FromSeconds(b));
        With(dir, session, w =>
        {
            var (bar, scroller, all, list) = (El<SeekBar>(w, "ClipSlider"), El<ScrollViewer>(w, "ClipScroller"), El<SeekBar>(w, "TimeSlider"), El<ListBox>(w, "Steps"));
            void Press(string name) { Buttons(w).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == name).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(); }
            double Scale() => bar.ActualWidth / scroller.ViewportWidth;
            double Seen() => bar.X(bar.Value) - scroller.HorizontalOffset;

            Assert.Equal(1, Scale(), 2);
            bar.Value = 6;
            Pump();
            var (seen, other) = (Seen(), all.ActualWidth);
            Press("動画ステップのタイムラインを拡大");
            Press("動画ステップのタイムラインを拡大");
            Assert.InRange(Scale(), 1.5, 1.6); // 1.25 倍を 2 回
            Assert.InRange(Seen(), seen - 2, seen + 2); // 現在位置は動かない
            Assert.Equal(other, all.ActualWidth); // 全編の方は変わらない
            for (var i = 0; i < 20; i++) Press("動画ステップのタイムラインを拡大");
            Assert.Equal(16, Scale(), 1); // 4 秒のうち 0.25 秒分まで
            bar.Value = 7.9;
            Pump();
            Assert.InRange(Seen(), 0, scroller.ViewportWidth);
            Press("動画ステップのタイムラインを縮小");
            Assert.Equal(12.8, Scale(), 1);

            bar.Value = 5;
            Buttons(w).First(b => b.Content as string == "開始位置").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Pump();
            Assert.Equal(12.8, Scale(), 1); // 区間を変えても拡大したまま
            Assert.InRange(Seen(), 0, scroller.ViewportWidth);
            list.SelectedIndex = 1;
            Pump();
            Assert.Equal(1, Scale(), 2); // 別のステップでは元に戻る
            Press("動画ステップのタイムラインを拡大");
            list.SelectedIndex = 2; // 動画でないステップを挟んでも
            Pump();
            list.SelectedIndex = 1;
            Pump();
            Assert.Equal(1, Scale(), 2);
            w.Width += 100; // 幅を変えても倍率は同じ
            Press("動画ステップのタイムラインを拡大");
            w.Width -= 100;
            Pump();
            Assert.Equal(1.25, Scale(), 2);
            Press("動画ステップのタイムラインを拡大");
            Press("動画ステップのタイムライン全体");
            Assert.Equal(1, Scale(), 2);
        });
    });

    [DesktopFact]
    public void 全編を見たあとも_動画のステップは見ていた所から再生し_止めたあとの切り替えも表示に出る() => InDir(dir =>
    {
        var session = Make(dir, 2);
        foreach (var file in new[] { "video.mp4", "video-2.mp4" })
        {
            Task.Run(() => VideoRecorder.Encode(Path.Combine(dir, file), 640, 480, Enumerable.Range(0, 150).Select(i => (Nv12.FromBgra(new byte[640 * 480 * 4], 640, 480), TimeSpan.FromSeconds(i / 15.0))))).GetAwaiter().GetResult();
            session.Videos.Add(new() { File = file, Mouse = [new(TimeSpan.FromSeconds(4), 5, 5, StepRecorder.Core.MouseAction.Left)] });
        }
        var step = session.Steps[1]; // 最初に選ばれるのは動画でないステップ
        (step.VideoFile, step.VideoStart, step.VideoEnd, step.VideoTime, step.TimelineVideo) = ("video.mp4", TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(2), "video.mp4");
        With(dir, session, w =>
        {
            var (all, clip, videos) = (El<SeekBar>(w, "TimeSlider"), El<SeekBar>(w, "ClipSlider"), El<ComboBox>(w, "FullVideoBox"));
            void Press(string text) { Buttons(w).First(b => b.Content as string == text).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(); }
            El<ListBox>(w, "Steps").SelectedIndex = 1;
            Pump();
            Assert.Same(El<ScrollViewer>(w, "ClipScroller"), typeof(SeekBar).GetField("scroller", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(clip));

            var toggle = Descendants(videos).OfType<System.Windows.Controls.Primitives.ToggleButton>().First();
            toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Null(Field("touched").GetValue(w)); // ドロップダウンを開いても、フォーカスを取らない

            clip.Value = 5;
            Pump();
            videos.SelectedIndex = 1;
            all.Value = 7;
            Press("区間の開始");
            Press("▶ 再生");
            Assert.InRange(clip.Value, 5, 7.9);
            Assert.Equal((1, 7.0, "0:07.0 〜 ?"), (videos.SelectedIndex, all.Value, El<TextBlock>(w, "RangeLabel").Text));

            Press("■ 停止");
            var marks = El<MouseOverlayView>(w, "MouseView");
            Assert.Single(marks.Marks);
            El<CheckBox>(w, "MouseBox").IsChecked = false;
            Assert.Empty(marks.Marks);

            Press("▶ 再生");
            all.Value = 6; // 再生中に全編へ移っても、続きから
            Pump();
            var left = clip.Value;
            Press("▶ 再生");
            Assert.InRange(clip.Value, left, 7.9);
            clip.Value = 6; // 再生中に動かしたら、止めてそこを出す
            Pump();
            Assert.Equal((false, true, 6.0), (Field("clipPlaying").GetValue(w), Field("clipSeeking").GetValue(w), clip.Value));

            Press("▶ 再生");
            Press("終了位置"); // 再生中に区間を変えたら止める
            Assert.Equal(false, Field("clipPlaying").GetValue(w));
            Assert.Equal(clip.SelectionEnd, step.VideoEnd!.Value.TotalSeconds, 3);
        });
    });

    static IEnumerable<DependencyObject> Descendants(DependencyObject parent) =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent)).Select(i => VisualTreeHelper.GetChild(parent, i)).SelectMany(c => Descendants(c).Prepend(c));

    [DesktopFact]
    public void 動画のステップの再生ボタンは_開始位置の左にある() => InDir(dir =>
    {
        var session = Make(dir, 2);
        Task.Run(() => VideoRecorder.Encode(Path.Combine(dir, "clip.mp4"), 640, 480, Enumerable.Range(0, 30).Select(i => (Nv12.FromBgra(new byte[640 * 480 * 4], 640, 480), TimeSpan.FromSeconds(i / 15.0))))).GetAwaiter().GetResult();
        (session.Steps[0].VideoFile, session.Steps[1].VideoFile) = ("clip.mp4", "missing.mp4");
        With(dir, session, w =>
        {
            var play = El<Button>(w, "PlayButton");
            var start = Buttons(w).First(b => b.Content as string == "開始位置");
            var at = play.TranslatePoint(new(play.ActualWidth, 0), start);
            Assert.InRange(at.X, -20, 0);
            Assert.InRange(at.Y, -1, 1);
            El<ListBox>(w, "Steps").SelectedIndex = 1; // 動画が無くても再生ボタンは残し、押したときに知らせる
            Pump();
            Assert.Equal((true, false, false), (play.IsVisible, start.IsVisible, El<SeekBar>(w, "ClipSlider").IsVisible));
            El<ListBox>(w, "Steps").SelectedIndex = 0;
            Pump();
            Assert.Equal((true, true), (start.IsVisible, El<SeekBar>(w, "ClipSlider").IsVisible));
        });
    });

    [DesktopFact]
    public void 長い全編から短い全編のステップへ移っても_ステップの画像を出す() => InDir(dir =>
    {
        var session = Make(dir, 2);
        foreach (var (file, seconds) in new[] { ("video.mp4", 6), ("video-2.mp4", 2) })
        {
            Task.Run(() => VideoRecorder.Encode(Path.Combine(dir, file), 640, 480, Enumerable.Range(0, seconds * 10).Select(i => (Nv12.FromBgra(new byte[640 * 480 * 4], 640, 480), TimeSpan.FromSeconds(i / 10.0))), null, 10)).GetAwaiter().GetResult();
            session.Videos.Add(new() { File = file });
        }
        (session.Steps[0].VideoTime, session.Steps[0].TimelineVideo) = (TimeSpan.FromSeconds(5), "video.mp4");
        (session.Steps[1].VideoTime, session.Steps[1].TimelineVideo) = (TimeSpan.FromSeconds(1), "video-2.mp4");
        With(dir, session, w =>
        {
            Assert.Equal(5, El<SeekBar>(w, "TimeSlider").Value);
            El<ListBox>(w, "Steps").SelectedIndex = 1;
            Pump();
            Assert.Equal((1.0, 200.0, Visibility.Visible), (El<SeekBar>(w, "TimeSlider").Value, El<FrameworkElement>(w, "Stage").Width, El<Image>(w, "Picture").Visibility));
        });
    });

    [DesktopFact]
    public void 区間は1コマの長さまで縮められる() => InDir(dir =>
    {
        var session = Make(dir, 1);
        Task.Run(() => VideoRecorder.Encode(Path.Combine(dir, "clip.mp4"), 640, 480, Enumerable.Range(0, 30).Select(i => (Nv12.FromBgra(new byte[640 * 480 * 4], 640, 480), TimeSpan.FromSeconds(i / 10.0))), null, 10)).GetAwaiter().GetResult();
        (session.Steps[0].VideoFile, session.Steps[0].VideoStart) = ("clip.mp4", TimeSpan.FromSeconds(0.7));
        With(dir, session, w =>
        {
            var clip = El<SeekBar>(w, "ClipSlider");
            var y = SeekBar.BandTop + SeekBar.BandHeight / 2;
            clip.Press(new(clip.X(clip.SelectionEnd) + 4, y));
            clip.MoveTo(new(0, y));
            clip.Release();
            clip.HideBubble();
            Pump();
            Assert.Equal(0.8, session.Steps[0].VideoEnd!.Value.TotalSeconds, 3);
        });
    });

    [DesktopFact]
    public void 選んだステップと同じ時刻のフレームは_そのステップの後に入る() => InDir(dir =>
    {
        var session = Make(dir, 1);
        Task.Run(() => VideoRecorder.Encode(Path.Combine(dir, "video.mp4"), 640, 480, Enumerable.Range(0, 60).Select(i => (Nv12.FromBgra(new byte[640 * 480 * 4], 640, 480), TimeSpan.FromSeconds(i / 15.0))))).GetAwaiter().GetResult();
        session.Videos.Add(new() { File = "video.mp4" });
        // 秒の小数にして戻すと、前にずれる時刻
        var at = Enumerable.Range(0, 100000).Select(i => TimeSpan.FromTicks(20000001 + i)).First(t => TimeSpan.FromSeconds(t.TotalSeconds) < t);
        (session.Steps[0].VideoTime, session.Steps[0].TimelineVideo) = (at, "video.mp4");
        var first = session.Steps[0];
        With(dir, session, w =>
        {
            Buttons(w).First(b => b.Content as string == "このフレームをステップに追加").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Pump();
            Assert.Equal((2, 0, at), (session.Steps.Count, session.Steps.IndexOf(first), session.Steps[1].VideoTime));
        });
    });

    static IEnumerable<Button> Buttons(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Button b) yield return b;
            foreach (var found in Buttons(child)) yield return found;
        }
    }

    static void OpensWithBrokenImage(string dir, int length)
    {
        var session = Make(dir, 3);
        var path = Path.Combine(dir, session.Steps[1].ImageFile);
        File.WriteAllBytes(path, length < 0 ? new byte[500] : File.ReadAllBytes(path)[..length]);
        With(dir, session, w =>
        {
            var list = El<ListBox>(w, "Steps");
            Assert.Contains("画像を読めません", list.Items[1].ToString());
            Assert.DoesNotContain("画像を読めません", list.Items[0].ToString());
            list.SelectedIndex = 1;
            Pump();
            Assert.Null(El<Image>(w, "Picture").Source);
        });
    }
}
