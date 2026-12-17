namespace StepRecorder.Core;

/// <summary>終わらないかもしれない処理を見張る。長くかかっている間、何を待っているかを知らせる(固まったときに、どこで止まったかを後から分かるようにする)。</summary>
public static class SlowWait
{
    static readonly TimeSpan After = TimeSpan.FromSeconds(10), Every = TimeSpan.FromSeconds(60);

    /// <summary>body を実行する。after(既定は 10 秒)を過ぎても終わらなければ report に知らせ、その後も 1 分ごとに知らせる。state には、そのときの様子を返させる。report は別のスレッドから呼ぶ。</summary>
    public static void Run(string what, Action body, Action<string>? report, Func<string>? state = null, TimeSpan? after = null)
    {
        if (report == null) { body(); return; }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using var timer = new Timer(_ =>
        {
            // 見張りの失敗でアプリを落とさない
            try { report($"「{what}」が {clock.Elapsed.TotalSeconds:F0} 秒たっても終わりません{(state == null ? "" : $"({state()})")}"); }
            catch (Exception) { }
        }, null, after ?? After, Every);
        body();
    }
}
