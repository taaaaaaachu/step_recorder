using NAudio.CoreAudioApi;
using NAudio.Wave;
using StepRecorder.Core;

namespace StepRecorder.App;

/// <summary>
/// 録画している間の PC の音を録る(WASAPI のループバック)。対象がアプリならそのプロセスと子プロセスの音だけ、モニターなら PC 全体の音。
/// 届いた音は、動画の時計(now)に合わせて Timeline に並べる。now が null の間(一時停止中・録り始める前)の音は捨てる。
/// PC 全体の音は既定の機器から録るので、録っている間に既定の機器が替わったら、新しい機器で録り直す。
/// ponytail: アプリの音は録り始めたときのメインウィンドウのプロセスの木だけ。同じ exe の別プロセス(木の外)が鳴らした音は入らない
/// </summary>
sealed class AudioRecorder : IDisposable
{
    public const int Rate = 48000, Channels = 2, Bits = 16, BlockAlign = Channels * Bits / 8;
    const int Retries = 5; // 機器をつなぎ替えている間は、しばらく開けないことがある

    public readonly AudioTimeline Timeline = new(Rate, BlockAlign);
    readonly uint? pid;
    readonly Func<TimeSpan?> now;
    readonly Lock sync = new();
    readonly MMDeviceEnumerator? devices;
    readonly MMDeviceNotificationClient? changes;
    WasapiRecorder? recorder;
    bool closed;
    volatile Exception? failure;

    /// <summary>録り直せていない理由。録れていれば null。</summary>
    public Exception? Failure => failure;

    internal WasapiRecorder? Current => recorder;

    AudioRecorder(uint? pid, Func<TimeSpan?> now)
    {
        (this.pid, this.now) = (pid, now);
        if (pid == null) devices = new();
        try
        {
            recorder = Open();
            changes = devices?.CreateNotificationClient(false);
            if (changes == null) return;
            changes.DefaultDeviceChanged += (_, e) =>
            {
                if (e.Flow == DataFlow.Render && e.Role == Role.Console && e.DeviceId != null) Task.Run(() => Restart(null)); // この知らせの中では音の機能を呼べない
            };
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>pid のプロセスの木(null なら PC 全体)の音を録り始める。</summary>
    public static AudioRecorder Start(uint? pid, Func<TimeSpan?> now) => Task.Run(() => new AudioRecorder(pid, now)).GetAwaiter().GetResult(); // UI スレッドで待つと固まるため

    WasapiRecorder Open()
    {
        var builder = new WasapiRecorderBuilder().WithFormat(new WaveFormat(Rate, Bits, Channels)); // 共有モードなので Windows が変換してくれる
        builder = pid is { } p ? builder.WithProcessLoopback(p, ProcessLoopbackMode.IncludeTargetProcessTree)
            : builder.WithDevice(devices!.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console)).WithLoopbackCapture();
        var opened = Task.Run(async () => await builder.BuildAsync()).GetAwaiter().GetResult();
        opened.DataAvailable += (buffer, flags, _, _) =>
        {
            if (now() is { } t) Timeline.Add(buffer, t, (flags & AudioClientBufferFlags.Silent) != 0);
        };
        if (pid == null) opened.RecordingStopped += (_, _) => Task.Run(() => Restart(opened)); // 機器を外した
        try { opened.StartRecording(); }
        catch
        {
            opened.Dispose();
            throw;
        }
        return opened;
    }

    /// <summary>今の既定の機器で録り直す。stopped は止まったもの(もう録り直していれば何もしない)。</summary>
    internal void Restart(WasapiRecorder? stopped)
    {
        for (var i = 0; i < Retries; i++)
        {
            if (i > 0) Thread.Sleep(1000);
            lock (sync)
            {
                if (closed || (i > 0 ? recorder != null : stopped != null && recorder != stopped)) return;
                try
                {
                    var old = recorder;
                    recorder = null;
                    try { old?.Dispose(); } catch (Exception) { } // 外した機器のもの
                    recorder = Open();
                    failure = null;
                    return;
                }
                catch (Exception e) { failure = e; }
            }
        }
    }

    public void Dispose()
    {
        lock (sync) closed = true;
        changes?.Dispose();
        recorder?.StopRecording();
        recorder?.Dispose();
        devices?.Dispose();
    }
}
