using System.Diagnostics;

namespace StepRecorder.Core.Tests;

public class VideoClockTests
{
    static long Sec(double s) => (long)(s * Stopwatch.Frequency);

    [Fact]
    public void 過ぎた時点の時刻も_一時停止を除いて答える()
    {
        var now = Sec(100);
        var clock = new VideoClock(() => now);
        void At(double s, Action change) { now = Sec(s); change(); }
        double Time(double s) => Math.Round(clock.At(Sec(s)).TotalSeconds, 3);

        Assert.Equal(TimeSpan.Zero, clock.Elapsed);
        At(101, clock.Start);
        At(102, clock.Start); // 動いている間に呼んでも変わらない
        Assert.True(clock.IsRunning);
        At(105, clock.Stop);
        At(106, clock.Stop);
        Assert.False(clock.IsRunning);
        At(110, clock.Start);
        now = Sec(112);

        Assert.Equal(6, clock.Elapsed.TotalSeconds, 3);
        Assert.Equal(0, Time(100.5)); // 動かす前
        Assert.Equal(3, Time(104)); // 一時停止をまたいで遅れて処理しても、押した時点の時刻
        Assert.Equal(4, Time(108)); // 止まっている間
        Assert.Equal(5, Time(111));
        At(113, clock.Stop);
        now = Sec(120); // 止めてから遅れて処理しても、早い時刻にならない
        Assert.Equal(6, Time(112));
    }
}
