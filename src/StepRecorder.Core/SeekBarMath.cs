namespace StepRecorder.Core;

/// <summary>シークバーの計算。時刻は秒。</summary>
public static class SeekBarMath
{
    /// <summary>time の近く(within 秒以内)に目印があれば、いちばん近いものの時刻。無ければ time のまま。</summary>
    public static double Snap(double time, IEnumerable<double> marks, double within)
    {
        var best = time;
        foreach (var m in marks)
            if (Math.Abs(m - time) <= within) (within, best) = (Math.Abs(m - time), m);
        return best;
    }
}
