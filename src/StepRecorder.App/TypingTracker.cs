using System.Diagnostics;

namespace StepRecorder.App;

/// <summary>確定した入力。Pressed は打ち始めたときの Stopwatch の時刻。NewCell は、前の入力とは別のものか(編集欄を使い回す表の別のセルや、送信したあとの続きは、欄だけでは見分けられない)。</summary>
sealed record TypedInput(FocusedField Field, string Value, long Pressed, bool NewCell = false);

/// <summary>
/// 続けて打った文字が、どの欄への入力かを決める。フォーカスの移動は打鍵より遅れることも、候補の一覧へ一時的に移ることもあるので、
/// 押した直後と処理するときの欄と、欄の値の変化から判断する。value は欄の今の値を読む(値を持たなければ null)。
/// suggesting は候補の一覧を開いている入力欄を探す(候補がすぐ出る欄では、打った欄にフォーカスがあるところを一度も見られない)。
/// </summary>
sealed class TypingTracker(Func<FocusedField, string?> value, Func<FocusedField?> suggesting)
{
    static readonly TimeSpan LeaveTime = TimeSpan.FromSeconds(0.5); // 離れるキーやクリックから、フォーカスが移り終わるまでの余裕
    static readonly TimeSpan FreezeTime = TimeSpan.FromSeconds(3); // ブラウザーなどが固まって、古いフォーカスを返しているかもしれないとみなす時間

    FocusedField? typing;
    long started;
    bool unsure; // typing に打ったとは限らない。値が変わっていたときだけ入力とみなす
    FocusedField? lastField; // 最後に打った入力欄。離れたら null
    (string Id, long At) left = ("", 0); // Tab やクリックで離れた欄(ボタンなども含む)と、その時刻
    long leftAt; // 最後に離れた時刻
    bool quick; // 欄に残ることが多い操作(Esc など)で離れた。固まっているかもしれない間を長く取らない
    (string Id, nint Window) focus = ("", 0); // 最後に離れたあとに見えた、フォーカスのある部品と、そのウィンドウ
    bool composing; // 日本語入力の Enter のあとに文字を打った
    bool confirmed; // 日本語入力の Enter を打った。変換の確定か、送信か分からない
    bool entered; // Enter で離れた。送信しても同じ欄に残ることが多い
    string alsoLeft = ""; // 離れるキーを押したときに見えていた欄が、最後に打った欄と違えば、その欄。どちらを離れたか分からない
    bool canceled; // 日本語入力の取り消しで、空に戻ったかもしれない
    bool newCell; // typing は、表のセルから打ち始めた
    string resent = ""; // 日本語入力のまま送信した欄。その欄の次の入力は、前とは別のもの
    string cellEditor = ""; // 表のセルに打ったときの編集欄
    (string Id, string Value) known = ("", ""); // 値が分かっている欄と、その値
    (string Id, string Value) seen = ("", ""); // 打っている間に見えた、欄の最後の値

    /// <summary>文字を打った。field は押した直後の欄、now は処理するときの欄。打つ間に別の欄へ移っていれば、前の欄の入力を返す。</summary>
    public TypedInput? Type(FocusedField? field, FocusedField? now, long pressed)
    {
        // 離れたあとに別の部品が見えたら、移り終わっている(編集欄を使い回す表では、次のセルでも同じ欄になる)。候補の項目は、離れる途中の一覧かもしれない
        if (field is { Id: not "" } && pressed > left.At && (!field.IsOption || value(field) != null))
        {
            if (field.Id != left.Id) left = ("", 0);
            if (field.Id != alsoLeft) alsoLeft = "";
        }
        if (field != null) Probe(field, field.Value, typed: true);
        composing = true;
        TypedInput? done = null;
        if (confirmed && typing != null && field != null && field.Differs(typing) && IsCell(field)) // 日本語入力の Enter で確定して、次のセルへ移った
        {
            if (now is { IsInput: true } && now.Differs(typing)) done = Flush(); // 編集欄を使い回していれば、もう次のセルの値かもしれない
            (typing, newCell, confirmed) = (null, false, false);
        }
        if (typing != null && field is { IsInput: true } && field.Differs(typing)) // 候補の項目などへ移っただけなら、元の欄のまま
        {
            var passed = unsure && typing.Password; // 打たずに通り過ぎただけ(伏せ字なので、値では見分けられない)
            unsure = true;
            var cell = IsCell(typing);
            if (typing.IsInput && !passed) done = Flush();
            (typing, newCell) = (null, cell);
        }
        else if (typing != null && field?.Id == typing.Id && !Doubtful(field, pressed)) unsure = false; // 移り終わる時間が過ぎても、まだこの欄にいて、値も変わった
        if (typing == null)
        {
            (typing, started) = (Start(field, now, pressed), pressed);
            if (field != null && typing?.Differs(field) == true && IsCell(field)) newCell = true;
            if (newCell && typing is { IsInput: true }) cellEditor = typing.Id;
        }
        if (typing is { IsInput: true }) lastField = typing;
        foreach (var f in new[] { field, now })
            if (f is { Value: { } v } && f.Id == typing?.Id) seen = (f.Id, v);
        focus = (now ?? field) is { } f1 ? (f1.Id, f1.Window) : ("", 0);
        return done;
    }

    /// <summary>今打っているか、最後に打った入力欄。離れていれば null。</summary>
    public FocusedField? Current => lastField;

    /// <summary>文字を消すキーか、変換の取り消しを打った。空になったら、送信ではなく自分で消している。</summary>
    public void Erase() => (seen, confirmed) = (("", ""), false);

    /// <summary>離れたばかりの欄にまだフォーカスがあるように見えるか。打った文字は、次の欄(パスワード欄かもしれない)に入ることがある。</summary>
    public bool IsLeaving(FocusedField? field, long pressed) =>
        field is { Id: not "" } && field.Id == left.Id && Stopwatch.GetElapsedTime(left.At, pressed) < LeaveTime;

    /// <summary>at の時点で、離れた欄にまだフォーカスがあるように見えるだけかもしれないか。固まったアプリは、しばらく古いフォーカスを返し続けることがある。</summary>
    public bool MaybeLeft(FocusedField? field, long at) =>
        field is { Id: not "" } && (field.Id == left.Id || field.IsCached && field.Id == alsoLeft)
        && Stopwatch.GetElapsedTime(leftAt, at) < (field.IsCached && !quick ? FreezeTime : LeaveTime);

    /// <summary>field に打ったとは言い切れないか。Tab やクリックで離れたはずの欄がまだ見えていて、値も変わっていない(パスワードは値で見分けられないので、時間だけで決める)。</summary>
    bool Doubtful(FocusedField field, long pressed) =>
        IsLeaving(field, pressed) || !entered && MaybeLeft(field, pressed) && !field.Password && value(field) is { } v && (v == "" || Unchanged(field, v));

    /// <summary>記録した値が日本語入力の Enter のあと空になったか。なっていれば、日本語入力のまま送信している。</summary>
    bool Sent(FocusedField field, string? v) => confirmed && v == "" && field.Id == lastField?.Id && known.Id == field.Id && known.Value != "";

    /// <summary>離れる操作のあと、field にフォーカスがあり、値は v だった。送信や書式で変わった値を覚え直す。Enter で空になったのにまだフォーカスがあれば、送信は済んでいて、離れていない。</summary>
    void Probe(FocusedField field, string? v, bool typed)
    {
        if (Sent(field, v)) (typing, resent, confirmed, known) = (null, field.Id, false, (field.Id, ""));
        if (v == null || !field.IsInput || field.Password || field.Id == "" || field.Id != left.Id && field.Id != alsoLeft) return;
        if (entered && v == "" && known.Id == field.Id && known.Value != "") (left, alsoLeft) = (("", 0), "");
        if (v == "" || !typed && typing == null) known = (field.Id, v); // 打った時点の値は、離れたときに読んだ値より古いことがある
    }

    /// <summary>Enter のあと field の値全体が、打ち直した文字(typed。まだ途中までのこともある)に変わったか。変わっていれば、送信は済んでいて、離れていない。</summary>
    public bool Retyped(FocusedField field, string typed)
    {
        if (!entered || field.Password || field.Id != left.Id || known.Id != field.Id || field.Value is null or "" || field.Value == known.Value
            || !typed.StartsWith(field.Value, StringComparison.OrdinalIgnoreCase)) return false;
        (left, alsoLeft) = (("", 0), "");
        return true;
    }

    /// <summary>離れる操作のあと、まだ打たないうちに field にフォーカスがあった。離れたか確かでないままなら true。</summary>
    public bool Probe(FocusedField? field, long at)
    {
        if (field == null || typing != null && !confirmed) return false;
        focus = (field.Id, field.Window);
        Probe(field, field.Value, typed: false);
        return MaybeLeft(field, at);
    }

    bool IsCell(FocusedField field) => !field.IsInput && (!field.IsOption || value(field) != null);

    /// <summary>日本語入力の Enter を打った。すぐ送信すると値が消えるので、ここまでの値を確定させる。まだ値に入っていなければ待つ。</summary>
    public TypedInput? FlushComposition()
    {
        (confirmed, composing) = (true, false);
        if (typing is not { } t) return null;
        var before = (t, started, newCell, resent);
        if (Flush(sent: true) is { Value: not "" } done) return done;
        (typing, started, newCell, resent) = before;
        unsure = true; // 送信して空になっただけかもしれない
        return null;
    }

    /// <summary>日本語入力の Enter・Esc を打った。確定して値が変わることがあるので、最後に打った欄をもう一度確かめる。</summary>
    public void Confirm(FocusedField? field, long pressed, bool cancel)
    {
        if (typing != null || lastField == null || field == null || !field.IsOption && field.Differs(lastField)) return;
        (typing, started, unsure, newCell, canceled) = (lastField, pressed, true, false, cancel && composing);
    }

    /// <summary>上下の矢印などを打った。表のセルに打っていれば、隣のセルへ移るので入力を確定させる。候補の一覧が開いていれば、候補を選ぶだけ。</summary>
    public TypedInput? MoveRow()
    {
        if (cellEditor == "" || (typing ?? lastField)?.Id != cellEditor) return null;
        var before = (typing, started, unsure, newCell, known, seen, canceled, resent);
        var done = Flush(sent: true); // 一覧を探す間に編集欄が消えることがあるので、先に読む
        if (suggesting() != null)
        {
            (typing, started, unsure, newCell, known, seen, canceled, resent) = before;
            return null;
        }
        newCell = true;
        return done;
    }

    FocusedField? Start(FocusedField? field, FocusedField? now, long pressed)
    {
        unsure = false;
        if (field == null) return null;
        if (now is { IsOption: false } && now.Differs(field) && IsLeaving(field, pressed)) return now;
        // 表のセルは編集欄に変わる。値が変わっていなければ、前の欄を離れる処理が済む前に打っている
        if (now is { IsInput: true } && now.Differs(field) && (!field.IsInput || !field.Password && Unchanged(field, value(field)))) return now;
        unsure = Doubtful(field, pressed) || field.IsInput && !field.Password && now != null && now.Differs(field); // 次の部品(チェックボックスなど)を押しただけかもしれない
        if (!field.IsOption || value(field) != null || (lastField ?? suggesting()) is not { } origin) return field;
        unsure = true; // 候補の項目を選んだまま打ち足した
        return origin;
    }

    /// <summary>ほかの所へ移った。field は移る直前にフォーカスのあった部品。inside が今の欄の中だと答えれば(欄の中のクリックなど)、移っていないとみなす。quick は、欄に残ることが多い操作か。</summary>
    public void Leave(long pressed, FocusedField? field = null, Func<FocusedField, bool>? inside = null, bool quick = false)
    {
        if ((lastField ?? field) is not { } origin || origin.IsInput && inside?.Invoke(origin) == true) return;
        // 打たずに通り過ぎた欄では、調べ終える前に移っていると field は次の欄になる。直前に見えた部品と違えば、離れたのはそちら
        var id = lastField == null && !origin.IsCached && focus.Id != "" && focus.Window == origin.Window ? focus.Id : origin.Id; // 違うウィンドウなら、あとから開いた
        (left, leftAt, entered, this.quick) = (id != "" ? (id, pressed) : left, pressed, false, quick);
        if (origin is { IsInput: true, Password: false, Id: not "" } && value(origin) is { } v)
        {
            if (Sent(origin, v)) resent = origin.Id;
            known = (origin.Id, v);
        }
        alsoLeft = field != null && field.Id != origin.Id ? field.Id : "";
        lastField = null;
        (cellEditor, newCell, focus, confirmed, composing) = ("", false, ("", 0), false, false);
    }

    /// <summary>区切りのキー vk を field で押した。打たずに通り過ぎた欄と見分けるため、値を覚える。欄を離れうるかを返す。</summary>
    public bool Pass(FocusedField? field, int vk, long pressed)
    {
        const int VK_TAB = 0x09, VK_RETURN = 0x0D, VK_ESCAPE = 0x1B, VK_F1 = 0x70, VK_F24 = 0x87;
        // field を調べ終える前に移っていると、field は次の欄になる。直前に打った欄が分かっていれば、離れたのはその欄
        var next = lastField != null && field?.Differs(lastField) == true;
        var text = field is { IsInput: true, Password: false, Id: not "" } ? value(field) : null;
        // Enter やファンクションキーは送信や登録で欄を離れうる。候補の項目では候補を選ぶだけ、複数行の欄では改行するだけのことがある
        var leaves = vk == VK_TAB || vk is VK_ESCAPE or (>= VK_F1 and <= VK_F24) && field is not { IsOption: true }
            || vk == VK_RETURN && field is not ({ IsOption: true } or { IsMultiline: true }) && text?.Contains('\n') != true;
        if (leaves)
        {
            var last = known;
            Leave(pressed, field, quick: vk is not (VK_TAB or VK_RETURN));
            entered = vk == VK_RETURN;
            if (entered && known == (last.Id, "")) known = last; // 送信して、もう空になっている
        }
        if (!leaves && !next && text != null) known = (field!.Id, text); // パスワードは伏せ字なので、変わったか分からない
        return leaves;
    }

    /// <summary>入力を確定させる。打っていないか、値が取れなければ null。sent なら送信などをしうる操作なので、もう空か無くなっていれば、打っている間に見えた値を使う。</summary>
    public TypedInput? Flush(bool sent = false)
    {
        if (typing is not { } field) return null;
        var (cell, empty) = (newCell, canceled);
        (typing, newCell, canceled) = (null, false, false);
        var v = value(field);
        if (sent && v is null or "" && !field.Password && seen.Id == field.Id && seen.Value != "") v = seen.Value;
        seen = ("", "");
        if (v == null || unsure && (v == "" && !empty || Unchanged(field, v))) return null; // 空になったのは、登録などで消えただけかもしれない
        known = (field.Id, v);
        if (resent != "" && resent == field.Id) (cell, resent) = (true, "");
        return new(field, v, started, cell);
    }

    bool Unchanged(FocusedField field, string? v) => v != null && field.Id != "" && known == (field.Id, v);
}
