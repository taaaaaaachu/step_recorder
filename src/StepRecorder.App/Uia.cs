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

    /// <summary>フォーカスのある欄と、パスワード欄か(取れなければ念のため true。伏せる側に倒す)。取れなければ null。</summary>
    public static FocusedField? Focused()
    {
        var e = Try(() => AutomationElement.FocusedElement);
        return e == null ? null : new(e, Try(() => (object)e.Current.IsPassword) is not false, Try(() => string.Join('.', e.GetRuntimeId() ?? [])) ?? "",
            Try(() => e.Current.ControlType) is not { } type || type == ControlType.Edit || type == ControlType.Document || type == ControlType.ComboBox);
    }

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

    /// <summary>入力欄の現在値。パスワード欄は伏せ字。値を持たない部品は null。</summary>
    public static string? Value(AutomationElement e) => Try(() =>
    {
        if (e.Current.IsPassword) return "●●●●";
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
/// フォーカスのある欄。Id は RuntimeId(取れなければ空)。IsInput は文字の入力欄か(表のセルなどは false。種類が取れなければ true)。
/// 押した直後に調べると、まだ前の欄にある(Tab の処理が済んでいない)ことがあり、処理するときに調べると、もう次の欄にあることがある。
/// </summary>
sealed record FocusedField(AutomationElement Element, bool Password, string Id, bool IsInput)
{
    /// <summary>別の欄だと分かっているか。</summary>
    public bool Differs(FocusedField other) => Id != "" && other.Id != "" && Id != other.Id;

    /// <summary>打った文字を伏せるか。パスワード欄でないと分かったときだけ伏せない。セルは打つと編集欄に変わるので、欄が変わっていてもよい。</summary>
    public static bool Hides(FocusedField? pressed, FocusedField? now) =>
        pressed is not { Password: false } || now is not { Password: false } || pressed.IsInput && pressed.Id != now.Id;

    /// <summary>打ち始めた欄。押した直後の欄に入っていなければ(セルか、pressedUnchanged = 前に記録した値のまま)、処理するときの入力欄。</summary>
    public static FocusedField? Started(FocusedField? pressed, FocusedField? now, Func<bool> pressedUnchanged)
    {
        if (pressed == null || now is not { IsInput: true } || !now.Differs(pressed)) return pressed;
        return !pressed.IsInput || !pressed.Password && pressedUnchanged() ? now : pressed;
    }
}
