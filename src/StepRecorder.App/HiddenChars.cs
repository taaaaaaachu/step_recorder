namespace StepRecorder.App;

/// <summary>
/// どの欄に入ったか確かでないので、念のため伏せた文字。打ったように見えた欄に、そのあともフォーカスがあると分かったら戻す。
/// 欄の値の変化は根拠にしない(離れたときの整形や、値が遅れて届くことでも変わる)。
/// </summary>
sealed class HiddenChars
{
    readonly List<(string Id, Action Show)> items = [];

    public bool Any => items.Count > 0;

    /// <summary>field に打ったように見える文字を伏せた。show は文字を戻す。</summary>
    public void Add(FocusedField field, Action show)
    {
        if (field.Id != "") items.Add((field.Id, show));
    }

    /// <summary>フォーカスが field に落ち着いているのを見た。同じ欄の文字は戻し、ほかは伏せたままにする。戻したものがあるかを返す。</summary>
    public bool Settle(FocusedField field)
    {
        var shown = field.Password ? [] : items.Where(i => i.Id == field.Id).ToList();
        items.Clear();
        shown.ForEach(i => i.Show());
        return shown.Count > 0;
    }

    /// <summary>別の欄へ移ったかもしれない。伏せたままにする。</summary>
    public void Discard() => items.Clear();
}
