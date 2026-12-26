namespace StepRecorder.Core;

/// <summary>記録中のセッションにステップと操作を積む。</summary>
public sealed class Recording(Session session)
{
    readonly Step? before = session.Steps.LastOrDefault(); // 続けて記録する前の、最後のステップ

    public Session Session { get; } = session;

    public int NextId => Session.Steps.Count == 0 ? 1 : Session.Steps.Max(s => s.Id) + 1;

    public string NextImageFile => $"images/{NextId:D4}.png";

    public string NextVideoFile => $"videos/{NextId:D4}.mp4";

    /// <summary>次に録る全編の動画。1 本目は video.mp4、続けて記録した分は video-2.mp4 から。</summary>
    public string NextFullVideoFile
    {
        get
        {
            var n = 1;
            string Name() => n == 1 ? "video.mp4" : $"video-{n}.mp4";
            // 途中で落ちて全編の動画が載っていない記録でも、その時刻を持つステップがあれば避ける
            while (Session.FullVideo(Name()) != null || Session.Steps.Any(s => s.TimelineVideo == Name())) n++;
            return Name();
        }
    }

    /// <summary>
    /// 全編の動画 file の time から足したステップを入れる位置。その動画上の時刻が time 以前の最後のステップの直後
    /// (その動画の時刻を持たないステップは見ない)。どれも無ければ、その動画の最初のステップの前、それも無ければ末尾。
    /// </summary>
    public static int IndexByVideoTime(IReadOnlyList<Step> steps, string file, TimeSpan time)
    {
        var i = steps.Count - 1;
        while (i >= 0 && !(steps[i].TimelineVideo == file && steps[i].VideoTime <= time)) i--;
        if (i >= 0) return i + 1;
        var first = steps.ToList().FindIndex(s => s.TimelineVideo == file);
        return first >= 0 ? first : steps.Count;
    }

    /// <summary>
    /// 動画のステップを at で2つに分ける。st は at までになり、at からの写し(Id は newId)を返す。ファイルは分けず区間だけ変える。
    /// 操作は動画上の時刻で前後に振り分け(時刻の無いものは前)、説明が手で直していないものなら、それぞれ作り直す。
    /// キー・マウスは両方に残す(重ねるときに区間で絞る)。ポスターは呼ぶ側で作り直す。
    /// </summary>
    public static Step SplitVideo(Step st, TimeSpan at, int newId)
    {
        var after = SessionStore.Clone(new Session { Steps = [st] }).Steps[0];
        var edited = st.Description != Describe(st);
        after.Id = newId;
        (st.VideoEnd, after.VideoStart) = (at, at);
        st.Operations.RemoveAll(o => o.VideoTime >= at);
        after.Operations.RemoveAll(o => !(o.VideoTime >= at));
        if (!edited) (st.Description, after.Description) = (Describe(st), Describe(after));
        return after;
    }

    /// <summary>操作から作る説明。動画のステップで操作が無ければ「『画面名』の操作(動画)」。</summary>
    static string Describe(Step st) =>
        st.Operations.Count == 0 && st.Trigger == CaptureTrigger.Video ? VideoDescription(st.Window) : Describer.Describe(st.Operations);

    static string VideoDescription(WindowInfo window) => $"『{window.Title}』の操作(動画)";

    public Step AddStep(CaptureTrigger trigger, WindowInfo window, string imageFile,
        int width, int height, DateTimeOffset time, Operation? op = null)
    {
        var step = new Step
        {
            Id = NextId,
            Time = time,
            Trigger = trigger,
            ImageFile = imageFile,
            ImageWidth = width,
            ImageHeight = height,
            Window = window,
            ScreenName = window.Title,
        };
        if (trigger == CaptureTrigger.Video) step.Description = VideoDescription(window); // 操作が足されたらその説明に置き換わる
        Session.Steps.Add(step);
        if (op != null) Append(step, op);
        return step;
    }

    /// <summary>直近のステップに操作を足す。この記録で撮ったステップがまだ無ければ捨てて false。</summary>
    public bool AddOperation(Operation op)
    {
        if (Session.Steps.LastOrDefault() is not { } last || last == before) return false;
        Append(last, op);
        return true;
    }

    static void Append(Step step, Operation op)
    {
        var last = step.Operations.LastOrDefault();
        if (op.Kind == OperationKind.TextInput && last?.Kind == OperationKind.TextInput && !op.NewCell && SameElement(last.Element, op.Element))
            last.Text = op.Text; // 同じ欄への連続入力は1つにまとめる
        else
            step.Operations.Add(op);

        if (op.Element?.Rect is { } r && op.Kind == OperationKind.Click && !step.Highlights.Contains(r))
            step.Highlights.Add(r);
        step.Description = Describer.Describe(step.Operations);
    }

    /// <summary>同じ欄か。表の各行の欄のように名前が同じこともあるので、RuntimeId があればそれで見分ける。</summary>
    static bool SameElement(ElementInfo? a, ElementInfo? b)
    {
        if (a == null || b == null) return false;
        if (a.RuntimeId != "" && b.RuntimeId != "") return a.RuntimeId == b.RuntimeId;
        return a.Name == b.Name && a.AutomationId == b.AutomationId && a.ControlType == b.ControlType && (a.Name != "" || a.AutomationId != "");
    }
}
