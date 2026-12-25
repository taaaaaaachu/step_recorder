namespace StepRecorder.App.Tests;

public class TypingTrackerTests
{
    static FocusedField Field(string id, bool password = false, bool input = true) => new(null!, password, id, input);

    static readonly FocusedField Id = Field("ID"), Name = Field("氏名"), Pin = Field("PIN", password: true),
        Cell = Field("セル", input: false), Option = Field("候補", input: false);

    readonly Dictionary<string, string> values = [];
    readonly List<string> log = [];
    readonly TypingTracker tracker;

    public TypingTrackerTests() => tracker = new(f => f.Password ? "●●●●" : values.GetValueOrDefault(f.Id));

    void Add(TypedInput? t) { if (t != null) log.Add($"{t.Field.Id}={t.Value}@{t.Pressed}"); }
    void Type(FocusedField? field, FocusedField? now, long at) => Add(tracker.Type(field, now, at));
    void Key(FocusedField? field) { Add(tracker.Flush()); tracker.Pass(field); }

    [Fact]
    public void 続けて打った分は_打ち始めの時刻で1つになる()
    {
        Type(Id, Id, 1); Type(Id, Id, 2);
        values["ID"] = "ab";
        Key(Id);
        Assert.Equal(["ID=ab@1"], log);
        Add(tracker.Flush());
        Assert.Single(log);
    }

    [Fact]
    public void 同じ値をもう一度打っても残る() // 送信すると空になる欄など
    {
        values["ID"] = "ok";
        Type(Id, Id, 1); Key(Id);
        Type(Id, Id, 2); Key(Id);
        Assert.Equal(["ID=ok@1", "ID=ok@2"], log);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // 値の入った欄を打たずに通り過ぎる
    public void Tabの処理が済む前に打っても_移った先の欄に残る(bool typedId)
    {
        values["ID"] = "A001";
        if (typedId) Type(Id, Id, 1);
        Key(Id);
        log.Clear();
        Type(Id, Id, 2); // まだ前の欄
        Type(Name, Name, 3);
        values["氏名"] = "山田";
        Key(Name);
        Assert.Equal(["氏名=山田@3"], log);
    }

    [Fact]
    public void Tabの直後に1文字だけ打っても残る()
    {
        values["ID"] = "A001";
        Key(Id);
        Type(Id, Name, 1);
        values["氏名"] = "山";
        Key(Name);
        Assert.Equal(["氏名=山@1"], log);
    }

    [Fact]
    public void 打ってすぐ次の欄へ移っても_打った欄に残る()
    {
        Type(Pin, Name, 1);
        values["氏名"] = "既定";
        Add(tracker.Flush());
        values["ID"] = "1";
        Type(Id, Name, 2);
        Key(Name);
        Assert.Equal(["PIN=●●●●@1", "ID=1@2"], log);
    }

    [Fact]
    public void 桁が埋まって次の欄へ移っても_両方残る()
    {
        Type(Id, Id, 1);
        values["ID"] = "123";
        Type(Name, Name, 2);
        values["氏名"] = "4567";
        Key(Name);
        Assert.Equal(["ID=123@1", "氏名=4567@2"], log);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // 2 文字目で編集欄に変わる
    public void 表のセルに打つと_編集欄の値が残る(bool atOnce)
    {
        values["セル"] = "前の値";
        Type(Cell, atOnce ? Id : Cell, 1);
        Type(Id, Id, 2);
        values["ID"] = "150";
        Key(Id);
        Assert.Equal(atOnce ? "ID=150@1" : "ID=150@2", Assert.Single(log));
    }

    [Fact]
    public void 候補の一覧にフォーカスが移っても_最後の値が残る()
    {
        Type(Id, Option, 1);
        values["ID"] = "t";
        Type(Option, Option, 2);
        values["ID"] = "tokyo";
        Add(tracker.Flush()); // 手を止めた
        Type(Option, Option, 3);
        values["ID"] = "tokyo eki";
        Key(Option);
        Assert.Equal(["ID=tokyo@1", "ID=tokyo eki@3"], log);
    }

    [Fact]
    public void 入力欄でない所で打っても_前の欄の入力にしない()
    {
        values["ID"] = "a";
        Type(Id, Id, 1); Key(Id);
        Type(Option, Option, 2); Key(Option); // 一覧で頭文字を打って選ぶなど
        Type(null, null, 3); Key(null);
        Assert.Equal(["ID=a@1"], log);
    }

    [Fact]
    public void チェックボックスをSpaceで押しても_前の欄の入力にしない()
    {
        values["氏名"] = "山田";
        values["ID"] = "";
        Type(Name, Name, 1); Key(Name);
        Key(Id); // 空の欄を飛ばす
        Type(Option, Option, 2); Key(Option);
        Assert.Equal(["氏名=山田@1"], log);

        values["ID"] = "1000";
        Type(Id, Id, 3); Key(Id);
        values["ID"] = "1,000"; // 離れると書式が変わる
        Type(Option, Option, 4); Key(Option);
        Type(Id, Id, 5); Add(tracker.Flush());
        tracker.Leave(); // クリックで離れた
        values["ID"] = "";
        Type(Option, Option, 6); Add(tracker.Flush());
        Assert.Equal(["氏名=山田@1", "ID=1000@3", "ID=1,000@5"], log);
    }

    [Fact]
    public void Tabの処理が済む前にチェックボックスを押しても_前の欄の入力にしない()
    {
        values["氏名"] = "山田";
        Type(Name, Name, 1); Key(Name);
        Type(Name, Option, 2); Key(Option);
        Assert.Equal(["氏名=山田@1"], log);
    }

    [Fact]
    public void 候補を選んだまま_全部選んで打ち直しても残る()
    {
        Type(Id, Option, 1);
        values["ID"] = "tok";
        Add(tracker.Flush()); // Ctrl+A では欄を離れない(KeyClassifier.EditsInPlace)
        Type(Option, Option, 2);
        values["ID"] = "osaka";
        Key(Option);
        Assert.Equal(["ID=tok@1", "ID=osaka@2"], log);
    }
}
