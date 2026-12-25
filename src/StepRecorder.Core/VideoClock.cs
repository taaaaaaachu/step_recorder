using System.Diagnostics;

namespace StepRecorder.Core;

/// <summary>
/// 一時停止を除いた、動画上の時刻を刻む時計。操作は押したあと遅れて処理するので、過ぎた時点が動画のいつに当たるかも答える。
/// now は Stopwatch の時刻(テスト用に差し替えられる)。どのスレッドから呼んでもよい。
/// </summary>
public sealed class VideoClock(Func<long>? now = null)
{
    readonly Func<long> now = now ?? Stopwatch.GetTimestamp;
    readonly Lock sync = new();
    readonly List<(long Stamp, TimeSpan Time, bool Running)> changes = []; // 動かした・止めた時点と、そのときの動画上の時刻

    public bool IsRunning { get { lock (sync) return changes is [.., { Running: true }]; } }

    public TimeSpan Elapsed => At(now());

    public void Start() => Change(true);

    public void Stop() => Change(false);

    void Change(bool running)
    {
        lock (sync)
        {
            if (running == changes is [.., { Running: true }]) return;
            var stamp = now();
            changes.Add((stamp, At(stamp), running));
        }
    }

    /// <summary>stamp の時点の、動画上の時刻。止まっている間なら止めたとき、動かす前なら 0。</summary>
    public TimeSpan At(long stamp)
    {
        lock (sync)
        {
            var i = changes.FindLastIndex(c => c.Stamp <= stamp);
            if (i < 0) return TimeSpan.Zero;
            var c = changes[i];
            return c.Running ? c.Time + Stopwatch.GetElapsedTime(c.Stamp, stamp) : c.Time;
        }
    }
}
