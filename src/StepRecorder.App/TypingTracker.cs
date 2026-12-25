using System.Diagnostics;

namespace StepRecorder.App;

/// <summary>確定した入力。Pressed は打ち始めたときの Stopwatch の時刻。</summary>
sealed record TypedInput(FocusedField Field, string Value, long Pressed);

/// <summary>
/// 続けて打った文字が、どの欄への入力かを決める。フォーカスの移動は打鍵より遅れることも、候補の一覧へ一時的に移ることもあるので、
/// 押した直後と処理するときの欄と、欄の値の変化から判断する。value は欄の今の値を読む(値を持たなければ null)。
/// suggesting は候補の一覧を開いている入力欄を探す(候補がすぐ出る欄では、打った欄にフォーカスがあるところを一度も見られない)。
/// </summary>
sealed class TypingTracker(Func<FocusedField, string?> value, Func<FocusedField?> suggesting)
{
    static readonly TimeSpan LeaveTime = TimeSpan.FromSeconds(0.5); // 離れるキーやクリックから、フォーカスが移り終わるまでの余裕


    FocusedField? typing;
    long started;
    bool unsure; // typing に打ったとは限らない。値が変わっていたときだけ入力とみなす
    FocusedField? lastField; // 最後に打った入力欄。離れたら null
    (string Id, long At) left = ("", 0); // Tab やクリックで離れた欄と、その時刻
    (string Id, string Value) known = ("", ""); // 値が分かっている欄と、その値

    /// <summary>文字を打った。field は押した直後の欄、now は処理するときの欄。打つ間に別の欄へ移っていれば、前の欄の入力を返す。</summary>
    public TypedInput? Type(FocusedField? field, FocusedField? now, long pressed)
    {
        // 離れたあとに別の部品が見えたら、移り終わっている(編集欄を使い回す表では、次のセルでも同じ欄になる)。候補の項目は、離れる途中の一覧かもしれない
        if (field is { Id: not "" } && field.Id != left.Id && pressed > left.At && (!field.IsOption || value(field) != null)) left = ("", 0);
        TypedInput? done = null;
        if (typing != null && field is { IsInput: true } && field.Differs(typing)) // 候補の項目などへ移っただけなら、元の欄のまま
        {
            var passed = unsure && typing.Password; // 打たずに通り過ぎただけ(伏せ字なので、値では見分けられない)
            unsure = true;
            if (typing.IsInput && !passed) done = Flush();
            typing = null;
        }
        else if (typing != null && field?.Id == typing.Id && !IsLeaving(field, pressed)) unsure = false; // 移り終わる時間が過ぎても、まだこの欄にいる
        if (typing == null) (typing, started) = (Start(field, now, pressed), pressed);
        if (typing is { IsInput: true }) lastField = typing;
        return done;
    }

    /// <summary>離れたばかりの欄にまだフォーカスがあるように見えるか。打った文字は、次の欄(パスワード欄かもしれない)に入ることがある。</summary>
    public bool IsLeaving(FocusedField? field, long pressed) =>
        field is { Id: not "" } && field.Id == left.Id && Stopwatch.GetElapsedTime(left.At, pressed) < LeaveTime;

    FocusedField? Start(FocusedField? field, FocusedField? now, long pressed)
    {
        unsure = false;
        if (field == null) return null;
        if (now is { IsOption: false } && now.Differs(field) && IsLeaving(field, pressed)) return now;
        // 表のセルは編集欄に変わる。値が変わっていなければ、前の欄を離れる処理が済む前に打っている
        if (now is { IsInput: true } && now.Differs(field) && (!field.IsInput || !field.Password && Unchanged(field, value(field)))) return now;
        unsure = IsLeaving(field, pressed) || field.IsInput && !field.Password && now != null && now.Differs(field); // 次の部品(チェックボックスなど)を押しただけかもしれない
        if (!field.IsOption || value(field) != null || (lastField ?? suggesting()) is not { } origin) return field;
        unsure = true; // 候補の項目を選んだまま打ち足した
        return origin;
    }

    /// <summary>ほかの所へ移った。inside が今の欄の中だと答えれば(欄の中のクリックなど)、移っていないとみなす。</summary>
    public void Leave(long pressed, Func<FocusedField, bool>? inside = null)
    {
        if (lastField == null || inside?.Invoke(lastField) == true) return;
        left = (lastField.Id, pressed);
        lastField = null;
    }

    /// <summary>区切りのキー vk を field で押した。打たずに通り過ぎた欄と見分けるため、値を覚える。</summary>
    public void Pass(FocusedField? field, int vk, long pressed)
    {
        const int VK_TAB = 0x09, VK_RETURN = 0x0D, VK_ESCAPE = 0x1B, VK_F1 = 0x70, VK_F24 = 0x87;
        // field を調べ終える前に移っていると、field は次の欄になる。直前に打った欄が分かっていれば、離れたのはその欄
        var next = lastField != null && field?.Differs(lastField) == true;
        // Enter やファンクションキーは送信や登録で欄を離れうる。候補の項目にいるときは、候補を選ぶだけで欄に残ることがある
        if (vk == VK_TAB || vk is VK_RETURN or VK_ESCAPE or (>= VK_F1 and <= VK_F24) && field is not { IsOption: true }) Leave(pressed);
        if (next || field is not { IsInput: true, Id: not "" }) return;
        if (vk == VK_TAB) left = (field.Id, pressed);
        if (!field.Password && value(field) is { } v) known = (field.Id, v); // パスワードは伏せ字なので、変わったか分からない
    }

    /// <summary>入力を確定させる。打っていないか、値が取れなければ null。</summary>
    public TypedInput? Flush()
    {
        if (typing is not { } field) return null;
        typing = null;
        var v = value(field);
        if (v == null || unsure && (v == "" || Unchanged(field, v))) return null; // 空になったのは、登録などで消えただけかもしれない
        known = (field.Id, v);
        return new(field, v, started);
    }

    bool Unchanged(FocusedField field, string? v) => v != null && field.Id != "" && known == (field.Id, v);
}
