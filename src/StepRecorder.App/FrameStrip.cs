using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace StepRecorder.App;

/// <summary>シークバーに出す小さなコマを、裏のスレッドで 1 枚ずつ取り出して覚えておく。Dispose 以外は作ったスレッドから呼ぶ。</summary>
sealed class FrameStrip : IDisposable
{
    const int Height = 120, MaxCached = 300;
    static readonly TimeSpan IdleClose = TimeSpan.FromSeconds(2); // 頼まれなくなったら動画のファイルを閉じる

    readonly string video;
    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    readonly SortedList<long, BitmapSource> cache = [];
    readonly object gate = new();
    List<long> wanted = []; // まだ取り出していないもの
    readonly HashSet<long> taken = []; // 取り出し中か、画面のスレッドへ渡している途中のもの
    HashSet<long> showing = []; // 最後に頼まれたもの。いっぱいになっても捨てない
    Thread? worker;
    bool stopped;

    /// <summary>頼んだコマが 1 枚できた。</summary>
    public event Action? Loaded;

    public FrameStrip(string video) => this.video = video;

    public string Video => video;

    /// <summary>times のコマを前から順に取り出す。前に頼んでまだのものは取りやめる。</summary>
    public void Want(IEnumerable<TimeSpan> times)
    {
        var all = times.Select(t => t.Ticks).Distinct().ToList();
        showing = [.. all];
        lock (gate)
        {
            if (stopped) return;
            var next = wanted = all.FindAll(t => !cache.ContainsKey(t) && !taken.Contains(t));
            if (next.Count == 0) return;
            if (worker == null)
            {
                worker = new Thread(Work) { IsBackground = true, Name = "frame-strip" };
                worker.Start();
            }
            else Monitor.Pulse(gate);
        }
    }

    /// <summary>time に最も近い、もう取り出してあるコマ。1 枚も無ければ null。</summary>
    public BitmapSource? Nearest(TimeSpan time)
    {
        if (cache.Count == 0) return null;
        var keys = cache.Keys;
        var (lo, hi) = (0, keys.Count - 1);
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (keys[mid] < time.Ticks) lo = mid + 1;
            else hi = mid;
        }
        if (lo > 0 && time.Ticks - keys[lo - 1] <= Math.Abs(keys[lo] - time.Ticks)) lo--;
        return cache.Values[lo];
    }

    public BitmapSource? Exact(TimeSpan time) => cache.GetValueOrDefault(time.Ticks);

    void Work()
    {
        VideoClips.Reader? reader = null;
        try
        {
            while (true)
            {
                long at;
                lock (gate)
                {
                    while (!stopped && wanted.Count == 0)
                        if (!Monitor.Wait(gate, IdleClose) && wanted.Count == 0)
                        {
                            reader?.Dispose(); // worker を外すと Stop が待たなくなるので、その前に閉じる
                            reader = null;
                            worker = null;
                            return;
                        }
                    if (stopped) return;
                    at = wanted[0];
                    wanted.RemoveAt(0);
                    taken.Add(at);
                }
                reader ??= VideoClips.Reader.Open(video);
                var small = Shrink(reader.Frame(TimeSpan.FromTicks(at)));
                ui.BeginInvoke(() => Add(at, small));
            }
        }
        catch (Exception) { lock (gate) stopped = true; } // 消された・壊れた動画。コマは出さない
        finally { reader?.Dispose(); }
    }

    void Add(long at, BitmapSource image)
    {
        lock (gate)
        {
            taken.Remove(at);
            if (stopped) return;
        }
        if (cache.Count >= MaxCached && cache.Keys.Where(t => !showing.Contains(t)).Select(t => (long?)t).MaxBy(t => Math.Abs(t!.Value - at)) is { } far) cache.Remove(far); // 出していない、遠いものから捨てる
        cache[at] = image;
        Loaded?.Invoke();
    }

    static BitmapSource Shrink(BitmapSource frame)
    {
        var scale = Math.Min(1, (double)Height / frame.PixelHeight);
        var small = new WriteableBitmap(new TransformedBitmap(frame, new ScaleTransform(scale, scale))); // 元の大きなコマを抱えないよう写す
        small.Freeze();
        return small;
    }

    /// <summary>取り出しをやめる。wait なら、動画のファイルを閉じるまで待つ。</summary>
    public void Stop(bool wait)
    {
        Thread? running;
        lock (gate)
        {
            stopped = true;
            wanted = [];
            running = worker;
            Monitor.Pulse(gate);
        }
        cache.Clear();
        if (wait) running?.Join(3000);
    }

    /// <summary>裏のスレッドが動いているか。</summary>
    public bool Running { get { lock (gate) return worker is { IsAlive: true }; } }

    public void Dispose() => Stop(wait: true);
}
