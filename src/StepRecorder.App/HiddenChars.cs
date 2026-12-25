namespace StepRecorder.App;

/// <summary>
/// どの欄に入ったか確かでないので、念のため伏せた文字。打ったように見えた欄(Field)に入ったと確かめられたら戻す。
/// 欄を離れたあとにまだその欄に見える間の文字(left)は、フォーカスでは確かめられない(固まったアプリは古いフォーカスを返す)ので、打った文字が欄の値に現れたときだけ戻す。
/// </summary>
sealed class HiddenChars
{
    readonly List<Action> items = [];
    bool left, ime, broken;
    string run = ""; // 伏せている文字の並び。broken なら、カーソルを動かすなどして値と比べられない
    string? before; // 離れたときの、欄の値

    /// <summary>伏せた文字を打ったように見えた欄。伏せた文字が無ければ null。</summary>
    public FocusedField? Field { get; private set; }

    /// <summary>field に打ったように見える文字 c を伏せた。before は離れたときの欄の値を返す。show は文字を戻す。</summary>
    public void Add(FocusedField field, string c, bool left, bool ime, Func<string?> before, Action show)
    {
        if (field.Id == "") return;
        if (Field?.Id != field.Id || this.left != left) Discard();
        if (Field == null) (Field, this.left, this.ime, this.before) = (field, left, true, left ? before() : null);
        this.ime &= ime;
        run += c;
        items.Add(show);
    }

    /// <summary>文字を 1 つ消すキーを打った。</summary>
    public void Back()
    {
        if (run == "") Break();
        else run = run[..^1];
    }

    /// <summary>カーソルを動かすなど、続けて打っても値の中で並ばないキーを打った。</summary>
    public void Break() => broken = Field != null;

    /// <summary>
    /// フォーカスが field に落ち着いているのを見た。同じ欄の文字は戻し、ほかは伏せたままにする。戻したものがあるかを返す。
    /// 表のセルなどに打って普通の入力欄が見えたときも、文字はそのどちらかに入っているので戻す。
    /// </summary>
    public bool Settle(FocusedField field)
    {
        if (!field.Password && field.Id != "" && Field != null && (field.Id == Field.Id || !Field.IsInput && field.IsInput)) return Show();
        Discard();
        return false;
    }

    /// <summary>欄の値 value に、伏せた文字が入っていれば戻す。戻したかを返す。</summary>
    public bool Prove(string? value)
    {
        if (Field == null || value == null) return false;
        static string Wide(string s) => string.Concat(s.Where(c => c > 0x7F));
        var typed = left && ime ? before != null && Wide(value) != Wide(before) // 日本語入力では、打った文字と値が違う
            : !broken && run != "" && Count(value) > (left ? before == null ? int.MaxValue : Count(before) : 0);
        return typed && Show();
    }

    /// <summary>text に、伏せた文字の並びがいくつあるか。</summary>
    int Count(string text) => Enumerable.Range(0, Math.Max(0, text.Length - run.Length + 1)).Count(i => string.Compare(text, i, run, 0, run.Length, StringComparison.OrdinalIgnoreCase) == 0);

    /// <summary>伏せた文字をすべて戻す。</summary>
    public bool Show()
    {
        var any = items.Count > 0;
        items.ForEach(show => show());
        Discard();
        return any;
    }

    /// <summary>別の欄へ移ったかもしれない。伏せたままにする。</summary>
    public void Discard()
    {
        items.Clear();
        (Field, run, before, broken) = (null, "", null, false);
    }
}
