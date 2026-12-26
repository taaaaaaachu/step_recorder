namespace StepRecorder.Core;

/// <summary>変わっていく値を、変わった時刻(Stopwatch)と一緒に少しの間覚え、過ぎた時点の値を答える。どのスレッドから呼んでもよい。</summary>
public sealed class Trail<T>(T first, long keep)
{
    readonly Lock sync = new();
    readonly List<(long Stamp, T Value)> changes = [(long.MinValue, first)];

    public void Add(long stamp, T value)
    {
        lock (sync)
        {
            if (EqualityComparer<T>.Default.Equals(changes[^1].Value, value)) return;
            changes.Add((stamp, value));
            var old = changes.FindLastIndex(c => c.Stamp <= stamp - keep);
            if (old > 0) changes.RemoveRange(0, old);
        }
    }

    /// <summary>stamp の時点の値。覚えているものより前なら、いちばん古いもの。</summary>
    public T At(long stamp)
    {
        lock (sync) return changes[Math.Max(0, changes.FindLastIndex(c => c.Stamp <= stamp))].Value;
    }
}
