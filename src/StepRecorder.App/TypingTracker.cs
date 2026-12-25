namespace StepRecorder.App;

/// <summary>確定した入力。Pressed は打ち始めたときの Stopwatch の時刻。</summary>
sealed record TypedInput(FocusedField Field, string Value, long Pressed);

/// <summary>
/// 続けて打った文字が、どの欄への入力かを決める。フォーカスの移動は打鍵より遅れることも、候補の一覧へ一時的に移ることもあるので、
/// 押した直後と処理するときの欄と、欄の値の変化から判断する。value は欄の今の値を読む(値を持たなければ null)。
/// </summary>
sealed class TypingTracker(Func<FocusedField, string?> value)
{
    FocusedField? typing;
    long started;
    bool unsure; // typing に打ったとは限らない。値が変わっていたときだけ入力とみなす
    FocusedField? lastField; // 最後に打った入力欄。離れたら null
    (string Id, string Value) known = ("", ""); // 値が分かっている欄と、その値

    /// <summary>文字を打った。field は押した直後の欄、now は処理するときの欄。打つ間に別の欄へ移っていれば、前の欄の入力を返す。</summary>
    public TypedInput? Type(FocusedField? field, FocusedField? now, long pressed)
    {
        TypedInput? left = null;
        if (typing != null && field is { IsInput: true } && field.Differs(typing)) // 候補の項目などへ移っただけなら、元の欄のまま
        {
            unsure = true;
            if (typing.IsInput) left = Flush();
            typing = null;
        }
        if (typing == null) (typing, started) = (Start(field, now), pressed);
        if (typing is { IsInput: true }) lastField = typing;
        return left;
    }

    FocusedField? Start(FocusedField? field, FocusedField? now)
    {
        unsure = false;
        if (field == null) return null;
        // 表のセルは編集欄に変わる。値が変わっていなければ、前の欄を離れる処理が済む前に打っている
        if (now is { IsInput: true } && now.Differs(field) && (!field.IsInput || !field.Password && Unchanged(field, value(field)))) return now;
        unsure = field.IsInput && !field.Password && now != null && now.Differs(field); // 次の部品(チェックボックスなど)を押しただけかもしれない
        if (!field.IsOption || lastField == null || value(field) != null) return field;
        unsure = true; // 候補の項目を選んだまま打ち足した
        return lastField;
    }

    /// <summary>ほかの所へ移った。inside が今の欄の中だと答えれば(欄の中のクリックなど)、移っていないとみなす。</summary>
    public void Leave(Func<FocusedField, bool>? inside = null)
    {
        if (lastField != null && inside?.Invoke(lastField) != true) lastField = null;
    }

    /// <summary>区切りのキー vk を field で押した。打たずに通り過ぎた欄と見分けるため、値を覚える。</summary>
    public void Pass(FocusedField? field, int vk)
    {
        const int VK_TAB = 0x09, VK_RETURN = 0x0D, VK_ESCAPE = 0x1B, VK_F1 = 0x70, VK_F24 = 0x87;
        // Enter やファンクションキーは送信や登録で欄を離れうる。候補の項目にいるときは、候補を選ぶだけで欄に残ることがある
        if (vk == VK_TAB || vk is VK_RETURN or VK_ESCAPE or (>= VK_F1 and <= VK_F24) && field is not { IsOption: true }) Leave();
        if (field is { IsInput: true, Id: not "" } && value(field) is { } v) known = (field.Id, v);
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
