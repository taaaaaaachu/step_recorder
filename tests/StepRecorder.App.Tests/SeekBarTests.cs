using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using StepRecorder.Core;

namespace StepRecorder.App.Tests;

public class SeekBarTests
{
    static readonly Color Red = Color.FromRgb(244, 67, 54);

    static SeekBar Make(double width = 624, double max = 60)
    {
        var bar = new SeekBar
        {
            Width = width, Maximum = max, Value = max / 3, SelectedMarker = 2,
            Markers = [new(5, 1, "一覧", "開くをクリック", Red), new(20, 2, "詳細", "保存をクリック", Red), new(20.5, 3, "詳細", "", Red), new(50, 4, "一覧", "", Colors.Gray)],
        };
        Lay(bar);
        return bar;
    }

    static void Lay(SeekBar bar)
    {
        bar.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        bar.Arrange(new(bar.DesiredSize));
        bar.UpdateLayout();
    }

    static byte[] Render(SeekBar bar)
    {
        Lay(bar);
        var (w, h) = ((int)bar.ActualWidth, (int)bar.ActualHeight);
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(bar);
        var px = new byte[w * h * 4];
        bmp.CopyPixels(px, w * 4, 0);
        return px;
    }

    static Point On(SeekBar bar, double time) => new(bar.X(time), SeekBar.BandTop + SeekBar.BandHeight / 2);

    [Fact]
    public void 押した所とドラッグした所の時刻になる() => WpfThread.Run(() =>
    {
        var bar = Make();
        bar.Press(On(bar, 30));
        Assert.Equal(30, bar.Value, 6);
        bar.MoveTo(On(bar, 40));
        Assert.Equal(40, bar.Value, 6);
        bar.MoveTo(new(9999, 0));
        Assert.Equal(60, bar.Value, 6);
        bar.MoveTo(new(-50, 0));
        Assert.Equal(0, bar.Value, 6);
        bar.Release();
        bar.MoveTo(On(bar, 45)); // 放したあとは動かさない
        Assert.Equal(0, bar.Value, 6);
        bar.HideBubble();
    });

    [Fact]
    public void 区間の端をつかんで動かせる() => WpfThread.Run(() =>
    {
        var bar = Make();
        var changes = new List<(double?, double?)>();
        bar.RangeChanged += (a, b) => changes.Add((a, b));
        (bar.IsSelectionRangeEnabled, bar.SelectionStart, bar.SelectionEnd, bar.MinRange) = (true, 10, 40, 1);
        Lay(bar);
        var y = On(bar, 0).Y;

        bar.Press(new(bar.X(10) - 4, y));
        bar.Release();
        Assert.Empty(changes); // 押しただけ

        // 1/1000 秒に収まらない端を、少し動かして元へ戻す
        (bar.SelectionStart, bar.SelectionEnd) = (31.0 / 15, 40);
        var grip = bar.X(31.0 / 15) - 4;
        bar.Press(new(grip, y));
        bar.MoveTo(new(grip + 30, y));
        bar.MoveTo(new(grip + 0.4, y));
        bar.Release();
        Assert.Empty(changes);
        Assert.Equal(31.0 / 15, bar.SelectionStart);
        bar.SelectionStart = 10;

        bar.Press(new(bar.X(10) - 4, y));
        bar.MoveTo(new(bar.X(15) - 4, y));
        Assert.Equal(15, bar.Value, 6); // 動かしている端のコマを見せる
        bar.Release();
        bar.Press(new(bar.X(40) + 4, y));
        bar.MoveTo(new(0, y)); // 開始より前へは行かない
        Assert.Equal("0:16.0", bar.BubbleTime); // 吹き出しは、マウスではなく端の時刻
        bar.Release();
        Assert.Equal(2, changes.Count);
        Assert.Equal(15, changes[0].Item1!.Value, 6);
        Assert.Null(changes[0].Item2);
        Assert.Equal(16, changes[1].Item2!.Value, 6);
        Assert.Equal((15, 16), (Math.Round(bar.SelectionStart, 6), Math.Round(bar.SelectionEnd, 6)));

        // つかめるのは区間の外側だけ。すぐ内側は、ふつうのシーク
        bar.Press(new(bar.X(15) + 3, y));
        Assert.InRange(bar.Value, 15.1, 15.5);
        bar.Release();
        Assert.Equal(2, changes.Count);
        bar.HideBubble();
    });

    [Fact]
    public void 区間の端を目印に吸い付かせると_目印の時刻そのままになる() => WpfThread.Run(() =>
    {
        const double At = 20.0334567;
        var bar = Make();
        bar.Markers = [new(At, 1, "一覧", "", Red)];
        (double?, double?) changed = default;
        bar.RangeChanged += (a, b) => changed = (a, b);
        (bar.IsSelectionRangeEnabled, bar.SelectionStart, bar.SelectionEnd) = (true, 10, 40);
        void Drag(double from, double to, double grip)
        {
            var y = On(bar, 0).Y;
            bar.Press(new(bar.X(from) + grip, y));
            bar.MoveTo(new(bar.X(to) + grip + 2, y));
            bar.Release();
        }
        Drag(10, At, -4);
        Assert.Equal((At, null), changed);
        bar.SelectionStart = 10;
        Drag(40, At, 4);
        Assert.Equal((null, At), changed);
        bar.HideBubble();
    });

    [Fact]
    public void 一コマまで縮めた区間の端をさらに縮めても_変えたことにしない() => WpfThread.Run(() =>
    {
        var bar = Make();
        var changes = 0;
        bar.RangeChanged += (_, _) => changes++;
        (bar.IsSelectionRangeEnabled, bar.MinRange) = (true, TimeSpan.FromSeconds(1.0 / 15).TotalSeconds);
        for (var i = 1; i < 200; i++)
        {
            (bar.SelectionStart, bar.SelectionEnd) = (TimeSpan.FromSeconds(i / 15.0).TotalSeconds, TimeSpan.FromSeconds((i + 1) / 15.0).TotalSeconds);
            var (x, y) = (bar.X(bar.SelectionEnd) + 6, On(bar, 0).Y);
            bar.Press(new(x, y));
            bar.MoveTo(new(x - 20, y));
            bar.Release();
        }
        Assert.Equal(0, changes);
        bar.HideBubble();
    });

    [Fact]
    public void とても広くても_長さが無くても描ける() => WpfThread.Run(() =>
    {
        foreach (var (width, max) in new[] { (624.0, 0.0), (20, 60), (8000, 36000) })
        {
            var bar = Make(width, max);
            bar.IsSelectionRangeEnabled = true;
            Render(bar);
        }
    });

    /// <summary>現在位置・選んだステップ・区間が絵に出る。</summary>
    [Fact]
    public void 位置と区間が絵に出る() => WpfThread.Run(() =>
    {
        var bar = Make();
        var plain = Render(bar);
        bar.Value = 40;
        var moved = Render(bar);
        Assert.False(plain.SequenceEqual(moved), "位置が出ない");
        bar.SelectedMarker = 4;
        var selected = Render(bar);
        Assert.False(moved.SequenceEqual(selected), "選んだステップが出ない");
        (bar.IsSelectionRangeEnabled, bar.SelectionStart, bar.SelectionEnd) = (true, 15, 45);
        Assert.False(selected.SequenceEqual(Render(bar)), "区間が出ない");
    });

    /// <summary>コマがたくさんたまっても、出しているコマは捨てず、出そろえば取り出しが止まる。</summary>
    [DesktopFact]
    public async Task コマがいっぱいになっても取り出しは止まる()
    {
        var dir = Directory.CreateTempSubdirectory("sr-strip-").FullName;
        var video = Path.Combine(dir, "v.mp4");
        await VideoRecorder.Encode(video, 64, 64, Enumerable.Range(0, 60).Select(i => (Nv12.FromBgra(new byte[64 * 64 * 4], 64, 64), TimeSpan.FromSeconds(i / 15.0))));
        WpfThread.Run(() =>
        {
            using var strip = new FrameStrip(video);
            var loaded = 0;
            strip.Loaded += () => loaded++;
            void Settle(Func<bool> done)
            {
                var until = DateTime.UtcNow.AddSeconds(30);
                while (!done() && DateTime.UtcNow < until) Dispatcher.CurrentDispatcher.Invoke(() => Thread.Sleep(10), DispatcherPriority.Background);
                Assert.True(done(), $"{loaded} 枚で止まった");
            }
            TimeSpan[] edges = [.. new[] { 0, 0.05, 0.1, 3.8, 3.85, 3.9 }.Select(TimeSpan.FromSeconds)];
            var middle = Enumerable.Range(0, 320).Select(i => TimeSpan.FromSeconds(1 + i * 0.005)).ToList();
            strip.Want(edges);
            Settle(() => loaded == 6);
            strip.Want(middle);
            Settle(() => loaded == 326);
            void Again() => strip.Want(edges); // 画面は、1 枚届くたびに描き直して頼み直す
            strip.Loaded += Again;
            Again();
            Settle(() => edges.All(t => strip.Exact(t) != null));
            var before = loaded;
            Dispatcher.CurrentDispatcher.Invoke(() => Thread.Sleep(300), DispatcherPriority.Background);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal(before, loaded);
            Settle(() => !strip.Running); // しばらく頼まれなければ、動画のファイルを閉じる
        });
        Directory.Delete(dir, true);
    }

    /// <summary>コマが裏で取り出され、帯に並ぶ。閉じたあとはファイルを消せる。</summary>
    [DesktopFact]
    public async Task フィルムには動画のコマが並ぶ()
    {
        var dir = Directory.CreateTempSubdirectory("sr-film-").FullName;
        var video = Path.Combine(dir, "v.mp4");
        await VideoRecorder.Encode(video, 320, 240, Enumerable.Range(0, 60).Select(i =>
        {
            var px = new byte[320 * 240 * 4];
            Array.Fill(px, (byte)(i < 30 ? 30 : 220));
            return (Nv12.FromBgra(px, 320, 240), TimeSpan.FromSeconds(i / 15.0));
        }));
        WpfThread.Run(() =>
        {
            var bar = Make(max: 4);
            (bar.Markers, bar.Value) = ([], 0);
            bar.SetVideo(video, 320, 240);
            int At(byte[] px, double time) => px[(40 * 624 + (int)bar.X(time)) * 4 + 1];
            var until = DateTime.UtcNow.AddSeconds(20);
            byte[] shot;
            do
            {
                shot = Render(bar);
                Dispatcher.CurrentDispatcher.Invoke(() => Thread.Sleep(20), DispatcherPriority.Background);
            } while (DateTime.UtcNow < until && !(At(shot, 1) < 70 && At(shot, 3) > 200));
            Assert.InRange(At(shot, 1), 0, 70);
            Assert.InRange(At(shot, 3), 200, 255);
            bar.CloseVideo();
            File.Delete(video);
        });
        Directory.Delete(dir, true);
    }
}
