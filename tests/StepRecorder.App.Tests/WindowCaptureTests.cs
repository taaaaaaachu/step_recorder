using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Media;
using StepRecorder.Core;
using static StepRecorder.App.Tests.Desktop;

namespace StepRecorder.App.Tests;

/// <summary>アプリの静止画。入力は送らない。</summary>
public sealed class WindowCaptureTests : IDisposable
{
    Process? sample;

    public void Dispose()
    {
        try { sample?.Kill(); } catch (InvalidOperationException) { }
    }

    /// <summary>
    /// DPI 非対応のアプリは 96 DPI で描き、拡大率が 100% でないモニターでは DWM が伸ばして見せている。
    /// PrintWindow はその伸ばす前の絵を返すので、そのまま貼ると右下が欠ける(システム DPI 対応のアプリを別の拡大率のモニターに置いたときも同じ)。
    /// </summary>
    [DesktopFact]
    public void 描くDPIとモニターのDPIが違うアプリも_ウィンドウ全体が写る()
    {
        var m = Monitors.All().Single(x => x.Primary);
        if (Monitors.ScalePercent(m.Handle) == 100) return; // ponytail: 拡大率 100% のメイン画面では確かめられない(xunit 2 は途中で Skip にできない)

        Environment.SetEnvironmentVariable("SAMPLE_DPI_UNAWARE", "1");
        try { sample = Open(SampleExe, "Lime"); }
        finally { Environment.SetEnvironmentVariable("SAMPLE_DPI_UNAWARE", null); }
        var hwnd = sample.MainWindowHandle;
        ColorWindow.Raise(hwnd);
        Wait(500);

        var shot = WindowCapture.Capture(hwnd)!;
        var frame = Native.FrameBounds(hwnd);
        Assert.Equal((frame.Width, frame.Height), (shot.Image.PixelWidth, shot.Image.PixelHeight));
        // タブの中は Lime。右下が欠けていれば、下の方は Lime にならない
        foreach (var (fx, fy) in new[] { (0.1, 0.5), (0.1, 0.85), (0.5, 0.85) })
        {
            var (x, y) = ((int)(shot.Image.PixelWidth * fx), (int)(shot.Image.PixelHeight * fy));
            var c = VideoE2ETests.ColorAt(shot.Image, x, y);
            Assert.True(Math.Abs(c.R - Colors.Lime.R) <= 6 && Math.Abs(c.G - Colors.Lime.G) <= 6 && Math.Abs(c.B - Colors.Lime.B) <= 6, $"({x},{y}) が {c}");
        }
    }

    /// <summary>隠れたウィンドウを PrintWindow で描かせると真っ黒になる。</summary>
    [DesktopFact]
    public void 撮るまでに隠れたダイアログは_黒く写さず残ったウィンドウを撮る()
    {
        var (main, dialog) = OpenDialog();
        var target = new AppTarget(sample!);
        ShowWindow(dialog, 0 /*SW_HIDE*/);

        var shot = target.Capture(dialog, false)!;
        Assert.Equal(main, shot.Window);
        Assert.Null(shot.Crop);
        Assert.InRange(BlackRatio(shot), 0, 0.2);
    }

    [DesktopFact]
    public void 撮っている最中に隠れても_黒く写らない()
    {
        var (_, dialog) = OpenDialog();
        var target = new AppTarget(sample!);
        for (var i = 0; i < 40; i++)
        {
            ShowWindow(dialog, 8 /*SW_SHOWNA*/);
            Wait(60);
            var delay = i; // 撮り始めてから隠すまでを少しずつずらす
            var hide = Task.Run(() => { var sw = Stopwatch.StartNew(); while (sw.ElapsedMilliseconds < delay) { } ShowWindow(dialog, 0); });
            var shot = target.Capture(dialog, false)!;
            hide.Wait();
            Assert.True(BlackRatio(shot) < 0.2, $"{delay} ms 後に隠したら {BlackRatio(shot):P0} が黒い");
        }
    }

    /// <summary>前のステップの保存などを待ってから撮ると、その間にダイアログが閉じてしまう。</summary>
    [DesktopFact]
    public void 処理が溜まっていても_クリックは押した直後の画面を撮る()
    {
        var (_, dialog) = OpenDialog();
        var dir = Path.Combine(Path.GetTempPath(), "sr-press-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        try
        {
            var engine = new RecorderEngine(new AppTarget(sample!), dir, new Settings { DefaultMode = RecordMode.Click });
            using var release = new ManualResetEventSlim();
            engine.StepCountChanged += n => { if (n == 1) release.Wait(5000); }; // 1 枚目の処理が長引いていることにする
            engine.Start();
            engine.CaptureManual();
            Wait(500);
            ColorWindow.Raise(dialog); // ほかのウィンドウの部品を取らないように
            var r = Find(dialog, new AndCondition(new PropertyCondition(AutomationElement.NameProperty, "閉じる"),
                new NotCondition(new PropertyCondition(AutomationElement.AutomationIdProperty, "Close")))).Current.BoundingRectangle; // タイトルバーの × も「閉じる」
            engine.Press(dialog, new(DateTimeOffset.Now, new((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2)), MouseButton.Left), MouseAction.Left, Stopwatch.GetTimestamp());
            Wait(700);
            ShowWindow(dialog, 0);
            Wait(200);
            release.Set();

            var session = engine.Stop();
            Assert.False(File.Exists(Path.Combine(dir, "error.log")));
            Assert.Equal(2, session.Steps.Count);
            Assert.Equal("確認", session.Steps[1].Window.Title);
            Assert.NotNull(session.Steps[1].Crop); // ダイアログの範囲
            Assert.Equal("『閉じる』ボタンをクリック", session.Steps[1].Description); // 閉じたあとの下にある部品ではない
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>テスト用アプリの確認ダイアログを、入力を送らずに開く。</summary>
    (nint Main, nint Dialog) OpenDialog()
    {
        sample = Open(SampleExe);
        var main = sample.MainWindowHandle;
        // UI Automation の Invoke はダイアログが閉じるまで返らず、その間はほかの問い合わせも詰まるので、メッセージで押す
        PostMessage(Find(main, "okButton").Current.NativeWindowHandle, 0x00F5 /*BM_CLICK*/, 0, 0);
        var app = new AppProcesses((uint)sample.Id);
        nint dialog = 0;
        Assert.True(Until(() => (dialog = WindowCapture.AppWindows(main, app).Select(w => w.Hwnd).FirstOrDefault(h => Native.Text(h) == "確認")) != 0), "ダイアログが開かない");
        Wait(500);
        return (main, dialog);
    }

    static double BlackRatio(Shot shot)
    {
        var px = VideoE2ETests.Bgr24(shot.Image);
        var crop = shot.Crop ?? new PixelRect(0, 0, shot.Image.PixelWidth, shot.Image.PixelHeight);
        var black = 0;
        for (var y = crop.Y; y < crop.Y + crop.Height; y++)
            for (var x = crop.X; x < crop.X + crop.Width; x++)
            {
                var i = (y * shot.Image.PixelWidth + x) * 3;
                if (px[i] < 9 && px[i + 1] < 9 && px[i + 2] < 9) black++;
            }
        return (double)black / (crop.Width * crop.Height);
    }

    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int show);
    [DllImport("user32.dll")] static extern bool PostMessage(nint window, uint msg, nint w, nint l);
}
