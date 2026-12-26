using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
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

    // WPF の Application はプロセスに 1 つしか作れないので、1 つのテストで続けて確かめる
    [DesktopFact]
    public void 編集画面の選択と壊れた画像()
    {
        var root = Path.Combine(Path.GetTempPath(), "sr-window-" + Guid.NewGuid());
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                KeepsStateAfterTextEdit(Path.Combine(root, "text"));
                ShowsSelectionAfterRegrouping(Path.Combine(root, "group"));
                ReturnsFromFullVideo(Path.Combine(root, "full"));
                foreach (var length in new[] { 0, 60, -1 }) OpensWithBrokenImage(Path.Combine(root, "broken" + length), length);
            }
            catch (Exception e) { error = ExceptionDispatchInfo.Capture(e); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(60000), "終わらない");
        error?.Throw();
        Directory.Delete(root, true);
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
