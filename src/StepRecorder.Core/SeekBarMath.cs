namespace StepRecorder.Core;

/// <summary>シークバーの見た目の計算。時刻は秒、位置は画素。</summary>
public static class SeekBarMath
{
    /// <summary>同じ画面が続く区間。</summary>
    public sealed record Chapter(string Name, double Start, double End);

    /// <summary>まとめて 1 つに描く目印。First は最初のものの番号(渡した並びでの位置)。</summary>
    public sealed record Cluster(int First, int Count);

    /// <summary>
    /// from〜to を width 秒ごとに区切り、操作の多さを 0〜1 で返す(いちばん多い所が 1)。
    /// 少ない所も見えるよう平方根にする。範囲の外の操作は数えない。
    /// </summary>
    public static double[] Density(IEnumerable<double> times, double from, double to, double width)
    {
        if (!(to > from) || !(width > 0)) return [];
        var bins = new double[(int)Math.Ceiling((to - from) / width)];
        foreach (var t in times)
            if (t >= from && t <= to) bins[Math.Min(bins.Length - 1, (int)((t - from) / width))]++;
        var max = bins.Max();
        return max == 0 ? bins : [.. bins.Select(b => Math.Sqrt(b / max))];
    }

    /// <summary>bins(Density の結果)の、位置 at(区切りの幅を 1 とする)での値。区切りの中央どうしをつなぐ。</summary>
    public static double Sample(double[] bins, double at)
    {
        if (bins.Length == 0) return 0;
        var x = Math.Clamp(at - 0.5, 0, bins.Length - 1);
        var i = (int)x;
        return i + 1 < bins.Length ? bins[i] + (bins[i + 1] - bins[i]) * (x - i) : bins[i];
    }

    /// <summary>時刻順の目印から、画面ごとの区間を作る。最初の区間は from から始まる。目印が無ければ名前の無い 1 つ。</summary>
    public static IReadOnlyList<Chapter> Chapters(IEnumerable<(double Time, string Name)> marks, double from, double to)
    {
        var list = new List<Chapter>();
        foreach (var (time, name) in marks)
        {
            var at = Math.Clamp(time, from, to);
            if (list.Count == 0) list.Add(new(name, from, to));
            else if (list[^1].Name != name)
            {
                if (at <= list[^1].Start) list[^1] = list[^1] with { Name = name };
                else
                {
                    list[^1] = list[^1] with { End = at };
                    list.Add(new(name, at, to));
                }
            }
        }
        return list.Count > 0 ? list : [new("", from, to)];
    }

    /// <summary>左から並んだ目印のうち、重なるものをまとめる。single は 1 つだけの、group はまとめたものの、次の目印までに要る幅。</summary>
    public static IReadOnlyList<Cluster> Clusters(IReadOnlyList<double> xs, double single, double group)
    {
        var list = new List<Cluster>();
        for (var i = 0; i < xs.Count; i++)
        {
            if (list.Count > 0 && xs[i] - xs[list[^1].First] < (list[^1].Count == 1 ? single : group)) list[^1] = list[^1] with { Count = list[^1].Count + 1 };
            else list.Add(new(i, 1));
        }
        return list;
    }

    /// <summary>time の近く(within 秒以内)に目印があれば、いちばん近いものの時刻。無ければ time のまま。</summary>
    public static double Snap(double time, IEnumerable<double> marks, double within)
    {
        var best = time;
        foreach (var m in marks)
            if (Math.Abs(m - time) <= within) (within, best) = (Math.Abs(m - time), m);
        return best;
    }
}
