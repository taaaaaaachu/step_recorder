using System.Windows.Automation;
using StepRecorder.Core;
using static StepRecorder.App.Native;

namespace StepRecorder.App;

/// <summary>UI Automation で部品情報を取る。対象アプリが応答しないこともあるので、すべて時間制限付きで失敗は null。</summary>
static class Uia
{
    const int TimeoutMs = 300;

    static T? Try<T>(Func<T?> f) where T : class
    {
        var t = Task.Run(() => { try { return f(); } catch { return null; } });
        return t.Wait(TimeoutMs) ? t.Result : null;
    }

    public static AutomationElement? FromPoint(int x, int y) => Try(() => AutomationElement.FromPoint(new(x, y)));

    /// <summary>フォーカスのある欄。取れなければ null。候補の項目は打つたびに作り直され、調べる間に消えることがあるので、消えたら調べ直す。</summary>
    public static FocusedField? Focused() => Try(() =>
    {
        for (var i = 0; ; i++)
        {
            try { return Describe(AutomationElement.FocusedElement); }
            catch (ElementNotAvailableException) when (i < 3) { }
        }
    });

    /// <summary>window の中で、候補の一覧を開いている入力欄。無ければ null。</summary>
    public static FocusedField? Suggesting(nint window) => Try(() =>
        AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(ExpandCollapsePattern.ExpandCollapseStateProperty, ExpandCollapseState.Expanded),
            new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ComboBox), new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)))) is { } e
            && Describe(e) is { IsInput: true } field ? field : null);

    // 部品の情報を、アプリの画面のスレッドがその場で答えるもの。固まっている間は答えが返らない
    static readonly string[] Direct = ["WPF", "WinForm", "Win32", "XAML"];

    internal static FocusedField Describe(AutomationElement e)
    {
        var type = e.Current.ControlType;
        // ブラウザーのページ本体は、URL を値に持つ読み取り専用の Document
        var input = type == ControlType.Edit || type == ControlType.ComboBox || type == ControlType.Spinner || type == ControlType.Document && !IsReadOnly(e);
        var text = !e.TryGetCurrentPattern(ValuePattern.Pattern, out _) && e.TryGetCurrentPattern(TextPattern.Pattern, out _); // 端末や文書
        return new(e, e.Current.IsPassword, string.Join('.', e.GetRuntimeId() ?? []), input,
            type == ControlType.ListItem || type == ControlType.DataItem || type == ControlType.TreeItem)
        {
            IsMultiline = input && type == ControlType.Document || text && type != ControlType.Edit,
            // 部品を UI Automation に出さないアプリでは、ウィンドウや枠にフォーカスがあるように見える
            IsUnknown = (type == ControlType.Window || type == ControlType.Pane || type == ControlType.Custom)
                && !text && !e.TryGetCurrentPattern(ValuePattern.Pattern, out _)
                && !e.TryGetCurrentPattern(GridItemPattern.Pattern, out _) && !e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _), // 表のセル
            IsCached = !Direct.Contains(e.Current.FrameworkId),
            IsButton = Buttons.Contains(type),
            IsItem = type == ControlType.ListItem || type == ControlType.TreeItem
                || type == ControlType.DataItem && !e.TryGetCurrentPattern(ValuePattern.Pattern, out _) && !e.TryGetCurrentPattern(GridItemPattern.Pattern, out _),
        };
    }

    static bool IsReadOnly(AutomationElement e) => e.TryGetCurrentPattern(ValuePattern.Pattern, out var p) && ((ValuePattern)p).Current.IsReadOnly;

    static readonly ControlType[] Buttons = [ControlType.CheckBox, ControlType.RadioButton, ControlType.Button, ControlType.SplitButton, ControlType.MenuItem, ControlType.TabItem];

    // 文字を打つ部品ではないが、ブラウザーでは空や URL の値を持つもの
    static readonly ControlType[] NotTyped = [ControlType.CheckBox, ControlType.RadioButton, ControlType.Button, ControlType.SplitButton,
        ControlType.Hyperlink, ControlType.MenuItem, ControlType.TabItem, ControlType.List, ControlType.Image];

    /// <summary>部品情報。矩形はスクリーン上の座標。</summary>
    public static ElementInfo? Info(AutomationElement? e) => e == null ? null : Try(() =>
    {
        var c = e.Current;
        var b = c.BoundingRectangle;
        PixelRect? rect = b.IsEmpty ? null : new((int)b.X, (int)b.Y, (int)b.Width, (int)b.Height);
        return new ElementInfo(NameOf(e), c.ControlType.ProgrammaticName.Replace("ControlType.", ""), c.AutomationId, rect) { RuntimeId = string.Join('.', e.GetRuntimeId() ?? []) };
    });

    /// <summary>矩形を、origin を左上とする画像内の座標に直す。部品が大きすぎる(ウィンドウ全体に近い)場合は矩形を付けない。</summary>
    public static ElementInfo InImage(ElementInfo e, RECT origin) => e with
    {
        Rect = e.Rect is { } r && (double)r.Width * r.Height < (double)origin.Width * origin.Height * 0.5
            ? r with { X = r.X - origin.Left, Y = r.Y - origin.Top } : null,
    };

    /// <summary>入力欄の現在値。パスワード欄は伏せ字。値を持たない部品と、文字を打つ所でない部品は null。</summary>
    public static string? Value(AutomationElement e) => Try(() =>
    {
        if (e.Current.IsPassword) return "●●●●";
        if (NotTyped.Contains(e.Current.ControlType) || e.Current.ControlType == ControlType.Document && IsReadOnly(e)) return null;
        return e.TryGetCurrentPattern(ValuePattern.Pattern, out var p) ? ((ValuePattern)p).Current.Value : null;
    });

    /// <summary>名前。無ければラベル(LabeledBy)の名前。</summary>
    static string NameOf(AutomationElement e)
    {
        var name = e.Current.Name;
        if (!string.IsNullOrWhiteSpace(name)) return name;
        return e.Current.LabeledBy?.Current.Name ?? "";
    }
}

/// <summary>
/// フォーカスのある欄。Id は RuntimeId(取れなければ空)。IsInput は文字の入力欄か(表のセルなどは false)。
/// IsOption は一覧の項目か。候補の一覧が出る欄では、打っている間も候補の項目にフォーカスがあるように見えることがある。
/// 押した直後に調べると、まだ前の欄にある(Tab の処理が済んでいない)ことがあり、処理するときに調べると、もう次の欄にあることがある。
/// </summary>
sealed record FocusedField(AutomationElement Element, bool Password, string Id, bool IsInput, bool IsOption = false)
{
    /// <summary>改行を打てる文書や端末か。</summary>
    public bool IsMultiline { get; init; }

    /// <summary>中の部品が見えず、どの欄に打っているか分からないか。</summary>
    public bool IsUnknown { get; init; }

    /// <summary>アプリが固まっている間も、古いフォーカスを答えうるか(ブラウザーなど、別のプロセスが控えから答えるもの)。</summary>
    public bool IsCached { get; init; }

    /// <summary>Space で押す・切り替える部品か。</summary>
    public bool IsButton { get; init; }

    /// <summary>一覧の項目か(値を持つ表のセルは除く)。</summary>
    public bool IsItem { get; init; }

    /// <summary>Space・Delete(vk)が、文字の入力ではなく部品の操作になるか。</summary>
    public bool IsOperatedBy(int vk) => vk == 0x20 ? IsButton : vk == 0x2E && IsItem;

    /// <summary>調べたときの前面のウィンドウ。</summary>
    public nint Window { get; init; }

    /// <summary>調べたときの欄の値。読んでいなければ null。</summary>
    public string? Value { get; init; }

    /// <summary>別の欄だと分かっているか。</summary>
    public bool Differs(FocusedField other) => Id != "" && other.Id != "" && Id != other.Id;

    /// <summary>打った文字を伏せるか。パスワード欄でないと分かったときだけ伏せない。セルは編集欄に変わり、候補の一覧が出る欄は候補の項目に移るので、入力欄から別の入力欄へ移ったときだけ伏せる。</summary>
    public static bool Hides(FocusedField? pressed, FocusedField? now) =>
        pressed is not { Password: false, IsUnknown: false } || now is not { Password: false, IsUnknown: false } || pressed.IsInput && now.IsInput && pressed.Id != now.Id;
}
