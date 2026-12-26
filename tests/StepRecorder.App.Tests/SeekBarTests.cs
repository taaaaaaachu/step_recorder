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

    public static TheoryData<SeekBarLook> Looks => [.. Enum.GetValues<SeekBarLook>()];

    static SeekBar Make(SeekBarLook look, double width = 624, double max = 60)
    {
        var bar = new SeekBar
        {
            Look = look, Width = width, Maximum = max, Value = max / 3, SelectedMarker = 2,
            Markers = [new(5, 1, "一覧", "開くをクリック", Red), new(20, 2, "詳細", "保存をクリック", Red), new(20.5, 3, "詳細", "", Red), new(50, 4, "一覧", "", Colors.Gray)],
            Activity = [1, 5, 5.2, 5.4, 20, 21, 22, 50],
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

    static Point On(SeekBar bar, double time) => new(bar.X(time), bar.Band().Top + bar.Band().Height / 2);

    [Theory, MemberData(nameof(Looks))]
    public void 押した所とドラッグした所の時刻になる(SeekBarLook look) => WpfThread.Run(() =>
    {
        var bar = Make(look);
        bar.Press(On(bar, 30));
        Assert.Equal(30, bar.Value, 6);
        bar.MoveTo(On(bar, 40));
        Assert.Equal(40, bar.Value, 6);
        bar.MoveTo(new(9999, 0));
        Assert.Equal(60, bar.Value, 6);
        bar.MoveTo(new(-50, 0));
        Assert.Equal(0, bar.Value, 6);
        bar.Release(new(-50, 0));
        bar.MoveTo(On(bar, 45)); // 放したあとは動かさない
        Assert.Equal(0, bar.Value, 6);
        bar.HideBubble();
    });

    [Theory, MemberData(nameof(Looks))]
    public void 区間の端をつかんで動かせる(SeekBarLook look) => WpfThread.Run(() =>
    {
        var bar = Make(look);
        var changes = new List<(double?, double?)>();
        bar.RangeChanged += (a, b) => changes.Add((a, b));
        (bar.IsSelectionRangeEnabled, bar.SelectionStart, bar.SelectionEnd, bar.MinRange) = (true, 10, 40, 1);
        Lay(bar);
        var y = On(bar, 0).Y;

        bar.Press(new(bar.X(10) - 4, y));
        bar.Release(new(bar.X(10) - 4, y));
        Assert.Empty(changes); // 押しただけ

        // 1/1000 秒に収まらない端を、少し動かして元へ戻す
        (bar.SelectionStart, bar.SelectionEnd) = (31.0 / 15, 40);
        var grip = bar.X(31.0 / 15) - 4;
        bar.Press(new(grip, y));
        bar.MoveTo(new(grip + 30, y));
        bar.MoveTo(new(grip + 0.4, y));
        bar.Release(new(grip + 0.4, y));
        Assert.Empty(changes);
        Assert.Equal(31.0 / 15, bar.SelectionStart);
        bar.SelectionStart = 10;

        bar.Press(new(bar.X(10) - 4, y));
        bar.MoveTo(new(bar.X(15) - 4, y));
        Assert.Equal(15, bar.Value, 6); // 動かしている端のコマを見せる
        bar.Release(new(bar.X(15) - 4, y));
        bar.Press(new(bar.X(40) + 4, y));
        bar.MoveTo(new(0, y)); // 開始より前へは行かない
        Assert.Equal("0:16.0", bar.BubbleTime); // 吹き出しは、マウスではなく端の時刻
        bar.Release(new(0, y));
        Assert.Equal(2, changes.Count);
        Assert.Equal(15, changes[0].Item1!.Value, 6);
        Assert.Null(changes[0].Item2);
        Assert.Equal(16, changes[1].Item2!.Value, 6);
        Assert.Equal((15, 16), (Math.Round(bar.SelectionStart, 6), Math.Round(bar.SelectionEnd, 6)));

        // つかめるのは区間の外側だけ。すぐ内側は、ふつうのシーク
        bar.Press(new(bar.X(15) + 3, y));
        Assert.InRange(bar.Value, 15.1, 15.5);
        bar.Release(new(bar.X(15) + 3, y));
        Assert.Equal(2, changes.Count);
        bar.HideBubble();
    });

    [Fact]
    public void 番号を押すとそのステップを知らせ_重なったものは順に選ぶ() => WpfThread.Run(() =>
    {
        var bar = Make(SeekBarLook.Pins);
        bar.SelectedMarker = 0;
        var clicked = new List<int>();
        bar.MarkerClicked += n => { clicked.Add(n); bar.SelectedMarker = n; };
        void Click(double time) { Render(bar); bar.Press(new(bar.X(time), 13)); bar.Release(new(bar.X(time), 13)); }
        bar.Value = 45;
        Render(bar);
        bar.Press(new(bar.X(5), 13));
        bar.MoveTo(new(bar.X(5), 13));
        Assert.Equal("0:05.0", bar.BubbleTime); // 押している間も、現在位置ではなく番号の時刻
        bar.Release(new(bar.X(5), 13));
        bar.HideBubble();
        Click(20); Click(20); Click(20); // 2 と 3 は重なっている
        Assert.Equal([1, 2, 3, 2], clicked);
        Assert.Equal(45, bar.Value); // シークはしない(選んだ側が決める)
    });

    [Theory, MemberData(nameof(Looks))]
    public void とても広くても_長さが無くても描ける(SeekBarLook look) => WpfThread.Run(() =>
    {
        foreach (var (width, max) in new[] { (624.0, 0.0), (20, 60), (8000, 36000) })
        {
            var bar = Make(look, width, max);
            bar.IsSelectionRangeEnabled = true;
            Render(bar);
        }
    });

    /// <summary>どの見た目でも、再生した所・ステップ・区間の外が絵に出る。STEP_RECORDER_LOOK_OUT があれば絵を保存する。</summary>
    [Theory, MemberData(nameof(Looks))]
    public void 位置と区間が絵に出る(SeekBarLook look) => WpfThread.Run(() =>
    {
        var bar = Make(look);
        var plain = Render(bar);
        bar.Value = 40;
        var moved = Render(bar);
        Assert.False(plain.SequenceEqual(moved), "位置が出ない");
        (bar.IsSelectionRangeEnabled, bar.SelectionStart, bar.SelectionEnd) = (true, 15, 45);
        Assert.False(moved.SequenceEqual(Render(bar)), "区間が出ない");
    });

    /// <summary>コマがたくさんたまっても、出しているコマは捨てず、出そろえば取り出しが止まる。</summary>
    [Fact]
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
    [Fact]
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
            var bar = Make(SeekBarLook.Film, max: 4);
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
