namespace StepRecorder.App.Tests;

public class TypingTrackerTests
{
    static FocusedField Field(string id, bool password = false, bool input = true) => new(null!, password, id, input);

    static readonly FocusedField Id = Field("ID"), Name = Field("氏名"), Pin = Field("PIN", password: true),
        Cell = Field("セル", input: false), Button = Field("ボタン", input: false), Option = Field("候補", input: false) with { IsOption = true };

    readonly Dictionary<string, string> values = [];
    readonly List<string> log = [];
    readonly TypingTracker tracker;

    public TypingTrackerTests() => tracker = new(f => f.Password ? "●●●●" : values.GetValueOrDefault(f.Id));

    void Add(TypedInput? t) { if (t != null) log.Add($"{t.Field.Id}={t.Value}@{t.Pressed}"); }
    void Type(FocusedField? field, FocusedField? now, long at) => Add(tracker.Type(field, now, at));
    void Key(FocusedField? field, int vk = 0x09) { Add(tracker.Flush()); tracker.Pass(field, vk); }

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
        Type(Button, Button, 2); Key(Button);
        Assert.Equal(["氏名=山田@1"], log);

        values["ID"] = "1000";
        Type(Id, Id, 3); Key(Id);
        values["ID"] = "1,000"; // 離れると書式が変わる
        Type(Button, Button, 4); Key(Button);
        Type(Id, Id, 5); Add(tracker.Flush());
        tracker.Leave(); // クリックで離れた
        values["ID"] = "";
        Type(Button, Button, 6); Add(tracker.Flush());
        Assert.Equal(["氏名=山田@1", "ID=1000@3", "ID=1,000@5"], log);
    }

    [Fact]
    public void Tabの処理が済む前にチェックボックスを押しても_前の欄の入力にしない()
    {
        values["氏名"] = "山田";
        Type(Name, Name, 1); Key(Name);
        Type(Name, Button, 2); Key(Button);
        Assert.Equal(["氏名=山田@1"], log);
    }

    [Theory]
    [InlineData(null)] // 手を止めた
    [InlineData(0x41)] // Ctrl+A
    [InlineData(0x0D)] // 候補を選ぶ Enter
    public void 打ち終えてから候補が選ばれても_続きが残る(int? vk)
    {
        Type(Id, Id, 1);
        values["ID"] = "tok";
        if (vk is { } k) Key(k == 0x0D ? Option : null, k);
        else Add(tracker.Flush());
        Type(Option, Option, 2);
        values["ID"] = "osaka";
        Add(tracker.Flush());
        Assert.Equal(["ID=tok@1", "ID=osaka@2"], log);
    }

    [Fact]
    public void 保存で欄が空になったあと一覧の項目に打っても_空の入力にしない()
    {
        Type(Id, Id, 1);
        values["ID"] = "山田";
        Key(null, 'S'); // Ctrl+S
        values["ID"] = "";
        Type(Option, Option, 2); Key(Option);
        Assert.Equal(["ID=山田@1"], log);
    }

    [Theory]
    [InlineData('A')] // Ctrl+A
    [InlineData(0x25)] // Ctrl+Shift+←
    [InlineData(0x28)] // Alt+↓
    [InlineData(0x76)] // F7(カタカナに変換)
    [InlineData(0x0D)] // 候補を選ぶ Enter
    [InlineData(0)] // 欄の中のクリック
    public void 候補を選んだまま打ち直しても_最後の値が残る(int vk)
    {
        Type(Id, Id, 1);
        Type(Option, Option, 2);
        values["ID"] = "tok";
        if (vk != 0) Key(vk is 0x0D or 0x76 ? Option : null, vk); // 修飾キー付きでは欄を調べない
        else { Add(tracker.Flush()); tracker.Leave(f => f == Id); }
        Type(Option, Option, 3);
        values["ID"] = "osaka";
        Key(Option);
        Assert.Equal(["ID=tok@1", "ID=osaka@3"], log);
    }

    [Theory]
    [InlineData(0x09, false)] // Tab
    [InlineData(0x0D, false)] // 入力欄での Enter
    [InlineData(0, false)] // ほかの所のクリック
    [InlineData(0x77, true)] // 入力欄での F8(登録など)
    public void 離れたあとで一覧の項目に打っても_前の欄の入力にしない(int vk, bool plain)
    {
        Type(Id, Id, 1);
        if (!plain) Type(Option, Option, 2);
        values["ID"] = "山田";
        if (vk != 0) Key(Id, vk);
        else { Add(tracker.Flush()); tracker.Leave(_ => false); }
        values["ID"] = ""; // 登録されて空になる
        Type(Option, Option, 3); Key(Option);
        Type(Button, Button, 4); Key(Button);
        Assert.Equal(["ID=山田@1"], log);
    }
}
