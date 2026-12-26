using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Media.Imaging;
using StepRecorder.Core;
using static StepRecorder.App.Native;

namespace StepRecorder.App;

/// <summary>
/// 記録エンジン。フックはフック専用スレッドで受けてすぐ返し(返すのが遅いと Windows にフックを外される)、
/// UI Automation・保存はすべてワーカースレッドで順番に処理する。Recording を触るのはワーカーだけ。
/// クリックの撮影だけは、前の処理を待つ間にダイアログが閉じたり開いたりしないよう、撮影専用のスレッドで押した直後に撮る。
/// </summary>
sealed class RecorderEngine
{
    readonly CaptureTarget target;
    readonly string dir;
    readonly bool captureCursor;
    readonly int fps;
    readonly bool recordVideo;
    readonly HashSet<(HotkeyModifiers, int)> ownHotkeys = []; // 記録用のホットキー自体は記録しない
    readonly Recording rec;
    readonly BlockingCollection<Action> queue = new();
    readonly BlockingCollection<Task<Taken?>> shots = new();
    readonly Thread worker, hookThread, shooter;
    readonly ManualResetEventSlim hookReady = new();
    uint hookThreadId;

    // フックの delegate は GC されないようフィールドで持つ
    readonly HookProc mouseProc, keyProc;

    // ワーカー専用の状態
    ClickEvent? lastClick;
    Step? lastClickStep;
    bool unsaved; // session.json にまだ書いていないステップか操作がある
    readonly TypingTracker typing = new(Value, () => Uia.Suggesting(GetForegroundWindow()));
    readonly HiddenChars hidden = new();
    (string Id, ElementInfo? Info) typed = ("", null); // 最後に打った欄の情報。確定するときには、もう消えていることがある
    readonly ConcurrentDictionary<string, bool> passwords = new(); // パスワード欄だった欄。「パスワードを表示」で普通の欄に変わっても伏せる
    nint lastTargetRoot;
    readonly Timer flushTimer, probeTimer;
    (MouseStroke Stroke, VideoRecorder Recorder)? held; // ボタンを押している間の、押したときの操作と、それを残した動画

    // フックスレッド専用。ボタンを押している間の動きを、DragInterval ごとにワーカーへ送る
    bool holding;
    long lastDragSent;
    static readonly TimeSpan DragInterval = TimeSpan.FromSeconds(1.0 / 60);
    const int DragThreshold = 4; // これより動かなければドラッグにしない(押したときの手ぶれ)

    // 動画(ワーカー専用)。clip はホットキーで録っている途中の動画のステップ、full は録画モードの全編(書き終えたら記録に載せる)
    (VideoRecorder Recorder, Step Step)? clip;
    volatile bool clipping; // clip があるか(フックスレッドが見る)
    VideoRecorder? full;
    FullVideo? fullVideo;

    public volatile RecordMode Mode;
    volatile bool paused;

    /// <summary>一時停止。操作も動画も録らない。動画に遅れずに効くよう、録画のスレッドが直接見る。</summary>
    public bool Paused
    {
        get => paused;
        set
        {
            paused = value;
            if (value) Enqueue(() => FlushAndLeave()); // 止める前に打った分までで確定する(停止中に打った分を読まない)
        }
    }

    /// <summary>ステップ数が変わった。ワーカースレッドから呼ばれる。</summary>
    public event Action<int>? StepCountChanged;

    /// <summary>動画のステップを録り始めた(true)・録り終えた(false)。ワーカースレッドから呼ばれる。</summary>
    public event Action<bool>? ClipChanged;

    /// <summary>録画を続けられないか、撮ったものを保存できなかった。渡すのは知らせる文言。ワーカースレッドから呼ばれる。</summary>
    public event Action<string>? Failed;

    /// <summary>保存できずに失ったステップの数。Stop のあとに見る。</summary>
    public int LostSteps { get; private set; }

    /// <summary>existing を渡すと、その記録の続きとして末尾に足す(続けて記録)。番号は既存の続きになるのでファイル名はぶつからない。</summary>
    public RecorderEngine(CaptureTarget target, string dir, Settings settings, Session? existing = null)
    {
        this.target = target;
        this.dir = dir;
        captureCursor = settings.CaptureCursor;
        fps = FrameRate.Valid(settings.Fps);
        recordVideo = settings.DefaultMode == RecordMode.Video;
        Mode = settings.DefaultMode;
        foreach (var text in new[] { settings.HotkeyCapture, settings.HotkeyPause, settings.HotkeyStop, settings.HotkeyClip })
            if (HotkeyInput.TryParse(text, out var mods, out var vk)) ownHotkeys.Add((mods, vk));
        lastTargetRoot = target.InitialWindow;
        rec = new Recording(existing ?? new Session { CreatedAt = DateTimeOffset.Now, TargetName = target.Name, Evidence = target.CollectEvidence() });
        mouseProc = MouseProc;
        keyProc = KeyProc;
        flushTimer = new Timer(_ => Enqueue(() =>
        {
            var input = Flush();
            if (hidden.Field == null || FocusedInTarget(Volatile.Read(ref moves)) is not { } f) return;
            SettleHidden(f, input, Stopwatch.GetTimestamp());
            if (f.Id == hidden.Field?.Id) flushTimer!.Change(1500, Timeout.Infinite); // まだ離れる途中かもしれないので、時間をおいて確かめる
        }));
        probeTimer = new Timer(_ => Enqueue(() =>
        {
            if (hidden.Field == null && typing.Probe(FocusedInTarget(Volatile.Read(ref moves)), Stopwatch.GetTimestamp())) probeTimer!.Change(probeMs *= 2, Timeout.Infinite);
        }));
        worker = new Thread(Work) { IsBackground = true, Name = "recorder-worker" };
        worker.SetApartmentState(ApartmentState.STA); // WPF の画像処理用
        shooter = new Thread(() => { foreach (var shot in shots.GetConsumingEnumerable()) shot.RunSynchronously(); }) { IsBackground = true, Name = "recorder-shooter" };
        shooter.SetApartmentState(ApartmentState.STA);
        hookThread = new Thread(HookLoop) { IsBackground = true, Name = "recorder-hooks" };
    }

    /// <summary>画面に見えているものを撮るか(自分のウィンドウを写らないようにする必要がある)。</summary>
    public bool CapturesScreen => target.CapturesScreen;

    /// <summary>今のステップ数(続けて記録なら前の分も入る)。始める前に読む。</summary>
    public int StepCount => rec.Session.Steps.Count;

    /// <summary>対象があるモニター。</summary>
    public nint MonitorHandle => target.MonitorHandle;

    public void Start()
    {
        worker.Start();
        shooter.Start();
        if (recordVideo) Enqueue(StartFullVideo);
        hookThread.Start();
        hookReady.Wait();
    }

    public void CaptureManual() => Enqueue(() =>
    {
        // 入力欄の読み取り(Flush)は時間がかかることがあるので、先に撮る
        var taken = clip == null && target.TryGetActiveWindow(lastTargetRoot, out var root) ? Take(root) : null;
        Flush();
        if (taken != null) AddShot(CaptureTrigger.Manual, taken, null);
    });

    /// <summary>撮ったものと、撮ったときのウィンドウの情報(保存するころにはもう閉じていることがある)と時刻(At は Stopwatch の時刻)。</summary>
    sealed record Taken(Shot Shot, WindowInfo Window, DateTimeOffset Time, long At);

    Taken? Take(nint root)
    {
        var (time, at) = (DateTimeOffset.Now, Stopwatch.GetTimestamp());
        var window = target.Describe(root);
        return target.Capture(root, captureCursor) is { } shot ? new(shot, shot.Window == root ? window : target.Describe(shot.Window), time, at) : null;
    }

    /// <summary>記録を止め、溜まった処理を終えてからセッションを返す。stage にはいま何をしているかを知らせる(ワーカースレッドからも呼ぶ)。</summary>
    public Session Stop(Action<string>? stage = null)
    {
        PostThreadMessage(hookThreadId, WM_QUIT, 0, 0);
        hookThread.Join();
        flushTimer.Dispose();
        probeTimer.Dispose();
        stage?.Invoke($"撮った画像を保存しています(残り {queue.Count} 件)");
        Enqueue(() =>
        {
            FlushAndLeave();
            if (clip != null || full != null) stage?.Invoke("動画を書き終えています");
            StopVideos();
        });
        queue.CompleteAdding();
        worker.Join();
        shots.CompleteAdding();
        shooter.Join();
        return rec.Session;
    }

    /// <summary>
    /// 動画のステップを録り始める。もう一度呼ぶと止めて、動画のステップを確定する。
    /// 録画モード(全編を録っている)では使えない(編集画面で全編から区間を切り出す)。
    /// </summary>
    public void ToggleClip() => Enqueue(() =>
    {
        if (recordVideo || Paused && clip == null) return;
        FlushAndLeave(quick: true);
        if (clip != null) { StopClip(); return; }
        // ステップは録り始めたら作り、録っている間の操作はこのステップに足す
        if (!target.TryGetActiveWindow(lastTargetRoot, out var root)) return;
        var file = rec.NextVideoFile;
        var recorder = StartVideo(root, file);
        var step = rec.AddStep(CaptureTrigger.Video, target.Describe(root), rec.NextImageFile,
            recorder.Width, recorder.Height, DateTimeOffset.Now);
        step.VideoFile = file;
        clip = (recorder, step);
        clipping = true;
        lastTargetRoot = root;
        StepCountChanged?.Invoke(rec.Session.Steps.Count);
        ClipChanged?.Invoke(true);
    });

    void StopClip()
    {
        if (clip is not var (recorder, step)) return;
        clip = null;
        clipping = false;
        try
        {
            Finish(recorder);
            unsaved = true;
            // ポスター(再生前に見せる画像)は動画の最初のフレーム。作れなくても、動画と操作は残す
            try
            {
                BitmapSource poster = null!;
                SlowWait.Run("動画の最初のフレームの取り出し", () => poster = VideoClips.Frame(Path.Combine(dir, step.VideoFile!), TimeSpan.Zero), Log);
                (step.ImageWidth, step.ImageHeight) = (poster.PixelWidth, poster.PixelHeight);
                WindowCapture.SavePng(poster, Path.Combine(dir, step.ImageFile));
            }
            catch (Exception e)
            {
                Log(e);
                Failed?.Invoke("動画の表紙を保存できませんでした");
            }
        }
        catch
        {
            rec.Session.Steps.Remove(step); // 動画の無いステップは残さない
            DeleteBroken(recorder, step.VideoFile!);
            LostSteps++;
            Failed?.Invoke("動画を保存できませんでした");
            StepCountChanged?.Invoke(rec.Session.Steps.Count);
            throw;
        }
        finally { ClipChanged?.Invoke(false); }
    }

    void StartFullVideo()
    {
        var file = rec.NextFullVideoFile;
        full = StartVideo(lastTargetRoot, file);
        fullVideo = new FullVideo { File = file };
    }

    /// <summary>録画を始める。音を録れなければ映像だけにし、理由を error.log に残す。</summary>
    VideoRecorder StartVideo(nint root, string file)
    {
        VideoRecorder recorder;
        try { recorder = target.StartVideo(root, Path.Combine(dir, file), captureCursor, () => paused, fps); }
        catch
        {
            Failed?.Invoke("録画を始められませんでした");
            throw;
        }
        if (recorder.AudioFailure is { } e) Log(new InvalidOperationException($"{file} の音を録れませんでした", e));
        recorder.Failure.ContinueWith(t => Enqueue(() => OnVideoFailed(recorder, t.Result)), TaskScheduler.Default);
        return recorder;
    }

    /// <summary>止めるまで気づけないと、その間の録画を丸ごと失うので、すぐに知らせる。</summary>
    void OnVideoFailed(VideoRecorder recorder, Exception e)
    {
        var isClip = clip?.Recorder == recorder;
        if (!isClip && full != recorder) return; // もう止めた
        Log(new InvalidOperationException("録画が途中で止まりました", e));
        Failed?.Invoke("録画が途中で止まりました");
        if (isClip) StopClip();
        else StopFullVideo();
    }

    /// <summary>録画を止める。途中で失敗していても、そこまでの動画を書けていれば使う。</summary>
    void Finish(VideoRecorder recorder)
    {
        try { recorder.Stop(Log); }
        catch (Exception e) when (recorder.HasVideo) { Log(e); }
    }

    /// <summary>書き終えられず再生できない動画を消す。空きを使い切っていると、続きの画像や記録も保存できない。</summary>
    void DeleteBroken(VideoRecorder recorder, string file)
    {
        if (recorder.HasVideo) return;
        try { File.Delete(Path.Combine(dir, file)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log(e); }
    }

    void Log(Exception e) => Log(e.ToString());

    readonly Lock logging = new(); // 止めるのを待っている間の見張り(SlowWait)は別のスレッドから書く

    void Log(string text)
    {
        // 空きが無い・保存先が外れたなどで書けなくても、記録は止めない
        try { lock (logging) File.AppendAllText(Path.Combine(dir, "error.log"), $"{DateTimeOffset.Now:O} {text}\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    void StopVideos()
    {
        try { StopClip(); }
        finally { StopFullVideo(); }
    }

    void StopFullVideo()
    {
        if (full is not { } recorder) return;
        full = null;
        try
        {
            Finish(recorder);
            rec.Session.Videos.Add(fullVideo!); // 書き終えられたときだけ記録に載せる
        }
        catch
        {
            DeleteBroken(recorder, fullVideo!.File);
            foreach (var s in rec.Session.Steps.Where(s => s.TimelineVideo == fullVideo!.File)) (s.VideoTime, s.TimelineVideo) = (null, null);
            throw;
        }
        finally { unsaved = true; }
    }

    void Enqueue(Action a)
    {
        try { queue.Add(a); } catch (InvalidOperationException) { } // 停止後に届いたものは捨てる
    }

    void Work()
    {
        foreach (var a in queue.GetConsumingEnumerable())
        {
            try { a(); }
            catch (Exception e) { Log(e); }
            if (!unsaved || queue.Count > 0) continue;
            try { SaveProgress(); }
            catch (Exception e) { Log(e); }
        }
    }

    /// <summary>止める前に落ちても開けるように、ここまでの記録を書く。録っている途中の動画のステップは、まだファイルが無いので除く。</summary>
    void SaveProgress()
    {
        unsaved = false;
        var s = rec.Session;
        var steps = s.Steps.Where(st => st != clip?.Step).ToList();
        if (steps.Count > 0 || s.Videos.Count > 0)
            SessionStore.Save(new Session { CreatedAt = s.CreatedAt, TargetName = s.TargetName, Evidence = s.Evidence, Steps = steps, Videos = s.Videos }, dir);
    }

    // ---- フックスレッド ----

    void HookLoop()
    {
        hookThreadId = GetCurrentThreadId();
        var mod = GetModuleHandle(null);
        var mouse = SetWindowsHookEx(WH_MOUSE_LL, mouseProc, mod, 0);
        var key = SetWindowsHookEx(WH_KEYBOARD_LL, keyProc, mod, 0);
        hookReady.Set();
        while (GetMessage(out _, 0, 0, 0) > 0) { }
        UnhookWindowsHookEx(mouse);
        UnhookWindowsHookEx(key);
    }

    nint MouseProc(int n, nint w, nint l)
    {
        if (n >= 0 && holding && (int)w is WM_MOUSEMOVE or WM_LBUTTONUP or WM_RBUTTONUP or WM_MBUTTONUP)
        {
            var up = (int)w != WM_MOUSEMOVE;
            if (up) holding = false;
            var now = Stopwatch.GetTimestamp();
            if (!Paused && (up || Stopwatch.GetElapsedTime(lastDragSent, now) >= DragInterval))
            {
                lastDragSent = now;
                var pt = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(l).pt;
                Enqueue(() => RecordDrag(pt, now, up));
            }
        }
        if (n >= 0 && !Paused && (int)w is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_MOUSEWHEEL or WM_MOUSEHWHEEL or WM_XBUTTONDOWN)
        {
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(l);
            var root = GetAncestor(WindowFromPoint(info.pt), GA_ROOT);
            if (target.OwnsClick(root, info.pt))
            {
                var pressed = Stopwatch.GetTimestamp();
                var up = (short)(info.mouseData >> 16) > 0; // ホイールの回した向き(横のホイールは正が右)
                switch ((int)w)
                {
                    case WM_MOUSEWHEEL: Enqueue(() => RecordMouse(info.pt, up ? MouseAction.WheelUp : MouseAction.WheelDown, pressed)); break;
                    case WM_MOUSEHWHEEL: Enqueue(() => RecordMouse(info.pt, up ? MouseAction.WheelRight : MouseAction.WheelLeft, pressed)); break;
                    case WM_XBUTTONDOWN:
                        // マウスの横の戻る・進むボタン。画面は撮らず、Alt+← などのキー操作と同じく操作として足す
                        var (side, name) = (info.mouseData >> 16) == 1 ? (MouseAction.Back, "マウスの戻るボタン") : (MouseAction.Forward, "マウスの進むボタン");
                        var at = DateTimeOffset.Now;
                        Enqueue(() =>
                        {
                            FlushAndLeave();
                            RecordMouse(info.pt, side, pressed);
                            AddOperation(new Operation { Kind = OperationKind.KeyPress, Keys = name, Time = at }, pressed);
                        });
                        break;
                    default:
                        var (button, action) = (int)w switch
                        {
                            WM_RBUTTONDOWN => (MouseButton.Right, MouseAction.Right),
                            WM_MBUTTONDOWN => (MouseButton.Middle, MouseAction.Middle),
                            _ => (MouseButton.Left, MouseAction.Left),
                        };
                        var ev = new ClickEvent(DateTimeOffset.Now, new(info.pt.X, info.pt.Y), button);
                        holding = true;
                        Press(root, ev, action, pressed);
                        break;
                }
            }
        }
        return CallNextHookEx(0, n, w, l);
    }

    /// <summary>root の上でボタンを押した。撮るのは今すぐ始め、残りはワーカーで順番に処理する。</summary>
    internal void Press(nint root, ClickEvent ev, MouseAction action, long pressed)
    {
        var shoots = Mode != RecordMode.Manual;
        Task<Taken?>? shot = null;
        // 部品も押した直後に調べる。順番を待つと、クリックで閉じたダイアログの下の部品を取ってしまう
        var element = shoots ? Task.Run(() => Uia.Info(Uia.FromPoint(ev.ScreenPoint.X, ev.ScreenPoint.Y))) : null;
        var moved = Interlocked.Increment(ref moves);
        var focus = Task.Run(() => FocusedInTarget(moved)); // 離れる欄
        if (shoots && !clipping) shots.Add(shot = new(() => Take(root)));
        Enqueue(() =>
        {
            var input = Flush(sent: true);
            var field = focus.GetAwaiter().GetResult();
            SettleHidden(field, input, pressed);
            hidden.Discard();
            StartProbe();
            typing.Leave(pressed, field, f => Uia.Info(f.Element)?.Rect is { } r
                && ev.ScreenPoint.X >= r.X && ev.ScreenPoint.X < r.X + r.Width && ev.ScreenPoint.Y >= r.Y && ev.ScreenPoint.Y < r.Y + r.Height);
            held = RecordMouse(new() { X = ev.ScreenPoint.X, Y = ev.ScreenPoint.Y }, action, pressed);
            if (shoots) OnClick(root, ev, pressed, shot, element!.GetAwaiter().GetResult());
        });
    }

    nint KeyProc(int n, nint w, nint l)
    {
        if (n >= 0 && !Paused && (int)w is WM_KEYDOWN or WM_SYSKEYDOWN)
        {
            var key = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(l);
            var vk = (int)key.vkCode;
            char? packet = vk == VK_PACKET ? (char)key.scanCode : null; // 文字だけを送り込む打鍵(SendInput の KEYEVENTF_UNICODE)は、文字が scanCode に入る
            var fg = GetForegroundWindow();
            if (target.OwnsKey(fg))
            {
                bool ctrl = KeyDown(VK_CONTROL), alt = KeyDown(VK_MENU), shift = KeyDown(VK_SHIFT), win = KeyDown(VK_LWIN) || KeyDown(VK_RWIN);
                var time = DateTimeOffset.Now;
                var pressed = Stopwatch.GetTimestamp(); // 動画上の時刻に直すため
                var moved = vk is 0x09 or 0x0D ? Interlocked.Increment(ref moves) : Volatile.Read(ref moves); // Tab・Enter
                // 打った欄は押した直後に調べる。順番を待つと次の欄へ移っていて、パスワードを伏せ損なう
                var field = ctrl || alt || win ? null : Task.Run(() => FocusedInTarget(moved));
                Enqueue(() => OnKey(fg, vk, ctrl, alt, shift, win, time, pressed, packet, field, moved));
            }
        }
        return CallNextHookEx(0, n, w, l);
    }

    int probeMs; // 離れる操作のあと、送信や書式で変わった値を次に読み直すまで

    void StartProbe() => probeTimer.Change(probeMs = 100, Timeout.Infinite);

    int moves; // 欄を移りうる操作(Tab・Enter・クリック)の数

    /// <summary>対象の中でフォーカスのある欄。対象の外へ移っていれば null。moved(打ったときの moves)のあとに欄を移りうる操作があれば、打った欄か分からないので null。</summary>
    FocusedField? FocusedInTarget(int moved)
    {
        if (Volatile.Read(ref moves) != moved || Uia.Focused() is not { } f) return null;
        var window = GetForegroundWindow();
        if (!target.OwnsKey(window) || Volatile.Read(ref moves) != moved) return null;
        f = f with { Window = window };
        if (f.Password && f.Id != "") passwords[f.Id] = true;
        if (passwords.ContainsKey(f.Id)) return f with { Password = true };
        return f.IsInput ? f with { Value = Uia.Value(f.Element) } : f;
    }

    static string? Value(FocusedField f) => f.Password ? "●●●●" : Uia.Value(f.Element);

    // ---- ワーカースレッド ----

    void OnClick(nint root, ClickEvent ev, long pressed, Task<Taken?>? shot, ElementInfo? element)
    {
        if (lastClickStep != null && ClickRules.IsDoubleClick(lastClick, ev, (int)GetDoubleClickTime(),
                GetSystemMetrics(SM_CXDOUBLECLK), GetSystemMetrics(SM_CYDOUBLECLK)))
        {
            // 2回目の押下は新しいステップ(動画なら新しい操作)にせず、直前のクリックをダブルクリックにする
            var op = lastClickStep.Operations.LastOrDefault(o => o.Kind == OperationKind.Click);
            if (op != null) op.DoubleClick = true;
            lastClickStep.Description = Describer.Describe(lastClickStep.Operations);
            lastClick = null;
            unsaved = true;
            return;
        }
        if (clip is var (_, clipStep))
        {
            // 動画を録っている間は撮らず、操作だけを動画のステップに足す(動画には強調枠を付けないので位置は持たない)
            AddOperation(new Operation { Kind = OperationKind.Click, Time = ev.Time, Button = ev.Button, Element = element == null ? null : element with { Rect = null } }, pressed);
            (lastClickStep, lastClick) = (clipStep, ev);
            return;
        }
        // 録画ボタンの動画を止めている間に押したものは撮り始めていないので、ここで撮る
        if ((shot == null ? Take(root) : shot.GetAwaiter().GetResult()) is not { } taken) return;
        var b = taken.Shot.Bounds;
        var click = new Operation
        {
            Kind = OperationKind.Click,
            Time = ev.Time,
            Button = ev.Button,
            Point = new(ev.ScreenPoint.X - b.Left, ev.ScreenPoint.Y - b.Top),
            Element = element == null ? null : Uia.InImage(element, b),
        };
        lastClickStep = AddShot(CaptureTrigger.Click, taken, click);
        lastClick = ev;
    }

    void OnKey(nint fg, int vk, bool ctrl, bool alt, bool shift, bool win, DateTimeOffset time, long pressed, char? packet, Task<FocusedField?>? focus, int moved)
    {
        var mods = (ctrl ? HotkeyModifiers.Ctrl : 0) | (alt ? HotkeyModifiers.Alt : 0) | (shift ? HotkeyModifiers.Shift : 0) | (win ? HotkeyModifiers.Win : 0);
        if (ownHotkeys.Contains((mods, vk))) return;
        var ime = ImeOpen(fg);
        var (kind, name) = KeyClassifier.Classify(vk, ctrl, alt, shift, win, ime);
        FocusedField? field, now = null;
        var operated = kind == KeyKind.Typing && vk is 0x20 or 0x2E && typing.Current == null && focus?.GetAwaiter().GetResult() is { } part
            && part.IsOperatedBy(vk) && (!typing.IsLeaving(part, pressed) || FocusedInTarget(moved)?.Id == part.Id); // 離れたばかりのボタンなら、次の欄に打ったのかもしれない
        if (operated)
            (kind, name) = (KeyKind.Shortcut, KeyClassifier.OperationName(vk, shift)); // ボタンを押す・一覧の項目を消す
        if (kind == KeyKind.Shortcut)
        {
            var input = Flush(sent: true); // 欄を調べ終えるのを待つ間に、ダイアログごと消えることがあるので先に読む
            field = focus?.GetAwaiter().GetResult();
            SettleHidden(field, input, pressed);
            if (typing.Pass(field, vk, pressed))
            {
                hidden.Discard();
                StartProbe();
            }
            AddOperation(new Operation { Kind = OperationKind.KeyPress, Keys = name, Time = time }, pressed);
        }
        else if (kind == KeyKind.Typing)
        {
            if (vk == 0x0D) AddInput(typing.FlushComposition());
            field = focus?.GetAwaiter().GetResult();
            now = FocusedInTarget(moved);
            if (vk is 0x0D or 0x1B) typing.Confirm(field, pressed, cancel: vk == 0x1B); // 日本語入力の確定・取消
            else AddInput(typing.Type(field, now, pressed));
            if (vk is 0x08 or 0x2E or 0x1B) typing.Erase(); // Backspace・Delete・日本語入力の Esc
            if (vk == 0x0D) StartProbe(); // 送信して空になったかを見る
            if (typing.Current is { Id: not "" } current && current.Id != typed.Id) typed = (current.Id, Uia.Info(current.Element));
            if (field != null && field.Id == hidden.Field?.Id) SettleHidden(field, null, pressed);
            else if (field != null) unsaved |= hidden.Settle(field);
            flushTimer.Change(1500, Timeout.Infinite); // 入力が止まったら確定させる
        }
        else
        {
            if (vk is 0x21 or 0x22 or 0x26 or 0x28) AddInput(typing.MoveRow()); // PageUp・PageDown・↑・↓
            field = focus?.GetAwaiter().GetResult();
        }
        if (operated) { RecordKey(fg, vk, ctrl, alt, shift, win, pressed, packet, hide: false, doubtful: null, left: false); return; }
        var hide = FocusedField.Hides(field, now);
        // 押したあとに別の普通の部品が見えれば、文字はそのどちらかに入っている(表のセルが編集欄に変わったなど)。候補の項目は、離れる途中の一覧かもしれない
        var left = typing.MaybeLeft(field, pressed) && now is null or { IsOption: true } || now?.Id == field?.Id && typing.MaybeLeft(field, pressed);
        RecordKey(fg, vk, ctrl, alt, shift, win, pressed, packet, hide, field is { Password: false, IsUnknown: false } && (now == null || left && !hide) ? field : null, left);
    }

    /// <summary>伏せた文字のうち、打ったように見えた欄に入ったと確かめられたものを戻す。field は at の時点でフォーカスのある欄、input は今確定した入力。</summary>
    void SettleHidden(FocusedField? field, TypedInput? input, long at)
    {
        if (hidden.Field is not { } origin) return;
        if (field?.Id == origin.Id)
        {
            if (!typing.MaybeLeft(field, at) || typing.Retyped(field, hidden.Run)) unsaved |= hidden.Settle(field);
        }
        else
        {
            unsaved |= hidden.SettleBy(input?.Field.Id == origin.Id ? input.Value : Value(origin));
            if (field != null) hidden.Discard(); // 別の欄が見えた。修飾キー付きのキーなどで調べていなければ、次の機会に確かめる
        }
    }

    /// <summary>
    /// 録画している間に押したキーを、動画に重ねるために動画上の時刻と一緒に残す(録画ボタンの動画はそのステップに、全編は記録に)。
    /// パスワード欄で打った文字(hide)は伏せる。どの欄に入ったか確かでない文字も、doubtful の欄に入ったと分かるまでは伏せる。
    /// </summary>
    void RecordKey(nint fg, int vk, bool ctrl, bool alt, bool shift, bool win, long pressed, char? packet, bool hide, FocusedField? doubtful, bool left)
    {
        var recorder = clip?.Recorder ?? full;
        if (recorder == null || KeyLabel.Of(vk, ctrl, alt, shift, win, packet ?? TypedChar(vk, shift, fg)) is not { } label) return;
        var text = label.IsChar && (hide || doubtful != null) ? "●" : label.Text;
        var keys = clip is var (_, step) ? step.Keys ??= [] : fullVideo!.Keys ??= [];
        if (label.IsChar && doubtful != null)
        {
            var i = keys.Count;
            hidden.Add(doubtful, label.Text, left, () => keys[i] = keys[i] with { Text = label.Text });
        }
        keys.Add(new KeyStroke(recorder.TimeAt(pressed), text, label.IsChar));
    }

    /// <summary>
    /// 録画している間のクリック・ホイールを、動画に重ねるために動画上の時刻と位置と一緒に残す(残し先はキーと同じ)。動画の外は残さない。
    /// 残したら、その操作と動画を返す。
    /// </summary>
    (MouseStroke, VideoRecorder)? RecordMouse(POINT point, MouseAction action, long pressed)
    {
        var recorder = clip?.Recorder ?? full;
        if (recorder?.ToVideo(point, pressed) is not { } p) return null;
        var list = clip is var (_, step) ? step.Mouse ??= [] : fullVideo!.Mouse ??= [];
        var stroke = new MouseStroke(recorder.TimeAt(pressed), p.X, p.Y, action);
        list.Add(stroke);
        return (stroke, recorder);
    }

    /// <summary>ボタンを押したまま動かした位置を、押したときの操作に足す(up なら離した位置)。少ししか動かしていなければ足さない。動画の外は足さない。</summary>
    void RecordDrag(POINT point, long at, bool up)
    {
        if (held is not var (stroke, recorder)) return;
        if (up) held = null;
        if (recorder != (clip?.Recorder ?? full) || recorder.ToVideo(point, at) is not { } p) return; // 押したときの動画をもう録っていない
        if (stroke.Drag == null && (up || Math.Abs(p.X - stroke.X) <= DragThreshold && Math.Abs(p.Y - stroke.Y) <= DragThreshold)) return;
        (stroke.Drag ??= []).Add(new MousePoint(recorder.TimeAt(at), p.X, p.Y));
    }

    /// <summary>入力中の欄の値を読み、入力操作として記録する。同じ欄への続きの入力は Recording が1つにまとめる。</summary>
    TypedInput? Flush(bool sent = false)
    {
        var input = typing.Flush(sent);
        AddInput(input);
        return input;
    }

    /// <summary>入力を確定させ、次に打つのは別の欄かもしれないことにする。</summary>
    void FlushAndLeave(bool quick = false)
    {
        var input = Flush();
        if (hidden.Field != null) SettleHidden(FocusedInTarget(Volatile.Read(ref moves)), input, Stopwatch.GetTimestamp());
        hidden.Discard();
        typing.Leave(Stopwatch.GetTimestamp(), quick: quick);
    }

    void AddInput(TypedInput? input)
    {
        if (input is not var (field, value, pressed, newCell)) return;
        var element = (Uia.Info(field.Element) ?? (typed.Id == field.Id ? typed.Info : null)) is { } info ? info with { Rect = null } : null;
        AddOperation(new Operation { Kind = OperationKind.TextInput, Time = DateTimeOffset.Now, Element = element, Text = value, NewCell = newCell }, pressed);
    }

    /// <summary>直近のステップに操作を足す。録画ボタンの動画の間なら、押した時刻(pressed)の動画上の時刻も持たせる。</summary>
    void AddOperation(Operation op, long pressed)
    {
        if (clip is var (recorder, _)) op.VideoTime = recorder.TimeAt(pressed);
        unsaved |= rec.AddOperation(op);
    }

    Step AddShot(CaptureTrigger trigger, Taken taken, Operation? op)
    {
        var shot = taken.Shot;
        lastTargetRoot = shot.Window;
        var file = rec.NextImageFile;
        try { WindowCapture.SavePng(shot.Image, Path.Combine(dir, file)); }
        catch
        {
            LostSteps++;
            Failed?.Invoke("画像を保存できませんでした");
            throw;
        }
        var step = rec.AddStep(trigger, taken.Window, file,
            shot.Image.PixelWidth, shot.Image.PixelHeight, taken.Time, op);
        step.Crop = shot.Crop; // 画像はアプリ全体。ダイアログなどを操作したときは、そのウィンドウだけが見えるようにトリミングしておく
        if (full != null) (step.VideoTime, step.TimelineVideo) = (full.TimeAt(taken.At), fullVideo!.File); // 録画モードなら、編集画面のタイムラインに目盛りを付ける
        unsaved = true;
        StepCountChanged?.Invoke(rec.Session.Steps.Count);
        return step;
    }
}
