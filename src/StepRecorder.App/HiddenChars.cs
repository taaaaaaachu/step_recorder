namespace StepRecorder.App;

/// <summary>どの欄に入ったか確かでないので、念のため伏せた文字。打ったように見えた欄(Field)に入ったと分かったら戻す。</summary>
sealed class HiddenChars
{
    readonly List<Action> items = [];
    bool left;

    /// <summary>伏せている文字の並び。</summary>
    public string Run { get; private set; } = "";

    /// <summary>伏せた文字を打ったように見えた欄。伏せた文字が無ければ null。</summary>
    public FocusedField? Field { get; private set; }

    /// <summary>field に打ったように見える文字 c を伏せた。left は、離れたはずの欄か。show は文字を戻す。</summary>
    public void Add(FocusedField field, string c, bool left, Action show)
    {
        if (field.Id == "") return;
        if (Field?.Id != field.Id || this.left != left) Discard();
        (Field, this.left) = (field, left);
        Run += c;
        items.Add(show);
    }

    /// <summary>
    /// フォーカスが field に落ち着いているのを見た。同じ欄の文字は戻し、ほかは伏せたままにする。戻したものがあるかを返す。
    /// 表のセルなどに打って普通の入力欄が見えたときも、文字はそのどちらかに入っているので戻す。
    /// </summary>
    public bool Settle(FocusedField field)
    {
        var same = !field.Password && field.Id != "" && Field != null && (field.Id == Field.Id || !Field.IsInput && field.IsInput);
        return Release(same);
    }

    /// <summary>打ったように見えた欄の値を読めた。文字が入っていれば戻し、入っていなければそのまま待つ。離れたはずの欄の値は遅れて変わることがあるので、当てにしない。</summary>
    public bool SettleBy(string? value) => !left && Run != "" && value?.Contains(Run, StringComparison.OrdinalIgnoreCase) == true && Release(true);

    /// <summary>別の欄へ移ったかもしれない。伏せたままにする。</summary>
    public void Discard() => Release(false);

    bool Release(bool show)
    {
        show &= items.Count > 0;
        if (show) items.ForEach(i => i());
        items.Clear();
        (Field, Run) = (null, "");
        return show;
    }
}
