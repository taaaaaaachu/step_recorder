using System.Diagnostics;

namespace StepRecorder.App.Tests;

public class TypingTrackerTests
{
    static FocusedField Field(string id, bool password = false, bool input = true) => new(null!, password, id, input) { IsCached = true };

    static readonly FocusedField Id = Field("ID"), Name = Field("氏名"), Pin = Field("PIN", password: true),
        Cell = Field("セル", input: false), Button = Field("ボタン", input: false), Option = Field("候補", input: false) with { IsOption = true };

    readonly Dictionary<string, string> values = [];
    readonly List<string> log = [];
    readonly TypingTracker tracker;
    FocusedField? opened; // 候補の一覧を開いている欄

    public TypingTrackerTests() => tracker = new(f => f.Password ? "●●●●" : values.GetValueOrDefault(f.Id), () => opened);

    void Add(TypedInput? t) { if (t != null) log.Add($"{t.Field.Id}={t.Value}@{t.Pressed}"); }
    void Type(FocusedField? field, FocusedField? now, long at) => Add(tracker.Type(field, now, at));
    void Key(FocusedField? field, int vk = 0x09) { Add(tracker.Flush()); tracker.Pass(field, vk, 0); }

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
        var later = Stopwatch.Frequency; // 1 秒後
        Type(Id, Id, 1); Key(Id, 0x0D);
        values["ID"] = "";
        Type(Id, Id, 2); // 送信してすぐ打ち始める
        values["ID"] = "ok";
        Type(Id, Id, later); Key(Id, 0x0D);
        Assert.Equal(["ID=ok@1", "ID=ok@2"], log);
        Type(Pin, Pin, later); Key(Pin, 0x0D);
        Type(Pin, Pin, later * 3); Key(Pin, 0x0D); // 暗証を打ち直す
        Assert.Equal(["PIN=●●●●@" + later, "PIN=●●●●@" + later * 3], log[2..]);
    }

    [Theory]
    [InlineData(true)] // Tab
    [InlineData(false)] // ほかの所のクリック
    public void 固まったアプリで前の欄が見え続けても_打っていない欄の値を残さない(bool tab)
    {
        var second = Stopwatch.Frequency;
        values["ID"] = "A001";
        if (tab) Key(Id); else tracker.Leave(0, Id, _ => false);
        for (var i = 1; i < 5; i++) Type(Id, Id, second * i / 2);
        Type(Pin, Pin, second * 3);
        Key(Pin);
        Assert.Equal(["PIN=●●●●@" + second * 3], log);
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
        tracker.Leave(0); // クリックで離れた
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
        else { Add(tracker.Flush()); tracker.Leave(0, Id, f => f == Id); }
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
        else { Add(tracker.Flush()); tracker.Leave(0, Id, _ => false); }
        values["ID"] = ""; // 登録されて空になる
        Type(Option, Option, 3); Key(Option);
        Type(Button, Button, 4); Key(Button);
        Assert.Equal(["ID=山田@1"], log);
    }

    [Fact]
    public void 候補がすぐ出て打った欄を一度も見られなくても_候補を開いている欄に残る()
    {
        opened = Id;
        Type(Option, Option, 1);
        values["ID"] = "tok";
        Key(Option);
        Assert.Equal(["ID=tok@1"], log);
    }

    [Fact]
    public void Tabのあとも前の欄に見える間に打って_値が変わらなければ前の欄の入力にしない()
    {
        values["ID"] = "ab";
        Type(Id, Id, 1); Key(Id);
        Assert.True(tracker.IsLeaving(Id, 2));
        Type(Id, Id, 2); Key(Id); // フォーカスの移動が追いつかないまま、さらに次へ
        Assert.Equal(["ID=ab@1"], log);
        Assert.False(tracker.IsLeaving(Name, 2));
        Assert.False(tracker.IsLeaving(Id, Stopwatch.Frequency)); // 1 秒たっても前の欄なら、移っていない
    }

    [Fact]
    public void Tabを字下げに使う欄では_続きも残る()
    {
        values["ID"] = "a";
        Type(Id, Id, 1); Key(Id);
        Type(Id, Id, 2);
        values["ID"] = "a\tb";
        Key(Id);
        Assert.Equal(["ID=a@1", "ID=a\tb@2"], log);
    }

    [Fact]
    public void Tabを押した欄を調べる前に移り終えていても_次の欄の入力が残る()
    {
        values["ID"] = "ab";
        Type(Id, Id, 1);
        Key(Pin); // Tab を押した欄として、次の欄が返る
        Type(Pin, Pin, 2);
        Key(Name);
        Assert.Equal(["ID=ab@1", "PIN=●●●●@2"], log);
    }

    [Fact]
    public void パスワード欄を打たずに通り過ぎてすぐ打っても_パスワードの入力にしない()
    {
        Key(Pin);
        Type(Pin, Pin, 1); // まだ暗証の欄に見える
        Type(Name, Name, 2);
        values["氏名"] = "山田";
        Key(Name);
        Key(Pin);
        Type(Pin, Button, 3); Key(Button); // 次のチェックボックスを Space で押す
        Assert.Equal(["氏名=山田@2"], log);
    }

    [Fact]
    public void 編集欄を使い回す表に同じ値を続けて打っても_どちらも残り_離れる途中とみなさない()
    {
        var cell = Cell with { IsOption = true }; // DataItem
        values["セル"] = "";
        values["ID"] = "120";
        Type(cell, Id, 1); Type(Id, Id, 2); Key(Id, 0x0D);
        Type(cell, cell, 3);
        Assert.False(tracker.IsLeaving(Id, 4));
        Type(Id, Id, 4); Key(Id, 0x0D);
        Assert.Equal(["ID=120@1", "ID=120@4"], log);
    }

    [Fact]
    public void 離れた部品がまだ見える間は_時間がたっても移っていないと決めない()
    {
        var later = Stopwatch.Frequency; // 1 秒後
        values["ID"] = "A001";
        Key(Id); // 打たずに Tab
        Type(Id, Id, later);
        Assert.True(tracker.MaybeLeft(Id, later * 2));
        Assert.False(tracker.MaybeLeft(Id, later * 4)); // これだけたてば、固まっているのではない
        Assert.True(tracker.MaybeLeft(Id with { IsCached = false }, 1));
        Assert.False(tracker.MaybeLeft(Id with { IsCached = false }, later)); // 固まれば答えないアプリなら、答えたフォーカスは今のもの
        Type(Pin, Pin, later + 1);
        Assert.False(tracker.MaybeLeft(Id, 1));

        Key(Id, 0x0D); // 打たずに Enter
        Assert.True(tracker.MaybeLeft(Id, 1));
        Key(Button);
        Assert.True(tracker.MaybeLeft(Button, 1));
        tracker.Leave(0, Id, _ => false); // 打たずにほかの所をクリック
        Assert.True(tracker.MaybeLeft(Id, 1));
        tracker.Leave(0, Button, _ => true); // ページの本体などは、中をクリックしても入力欄へ移りうる
        Assert.True(tracker.MaybeLeft(Button, 1));
    }

    [Fact]
    public void 複数行の欄での改行では離れない()
    {
        values["ID"] = "a\nb";
        Type(Id, Id, 1);
        Assert.False(tracker.Pass(Id, 0x0D, 0));
        Assert.False(tracker.Pass(Name with { IsMultiline = true }, 0x0D, 0));
        Assert.False(tracker.MaybeLeft(Id, 1));
        Assert.True(tracker.Pass(Id, 0x09, 0));
    }

    [Fact]
    public void 編集欄を使い回す表で_矢印で隣のセルへ移っても_どれも残る()
    {
        var cell = Cell with { IsOption = true };
        values["セル"] = "";
        List<bool> cells = [];
        void Add2(TypedInput? t) { Add(t); if (t != null) cells.Add(t.NewCell); }
        values["ID"] = "100"; Type(cell, Id, 1); Type(Id, Id, 2); Add2(tracker.MoveRow());
        values["ID"] = "2"; Type(cell, cell, 3); Type(Id, Id, 4); Add2(tracker.Flush()); // 手を止めた
        values["ID"] = "200"; Type(Id, Id, 5); Add2(tracker.MoveRow());
        Assert.Equal(["ID=100@1", "ID=2@4", "ID=200@5"], log);
        Assert.Equal([true, true, false], cells);
        Add(tracker.MoveRow());
        tracker.Leave(0, Id);
        Type(Name, Name, 6);
        values["氏名"] = "a";
        Assert.Null(tracker.MoveRow()); // ふつうの欄では、候補を選ぶ矢印などで区切らない
    }

    [Fact]
    public void 編集欄が開いたまま矢印で隣のセルへ移っても_別の入力になる()
    {
        List<TypedInput?> all = [];
        values["ID"] = "1"; Type(Cell, Id, 1); all.Add(tracker.MoveRow());
        values["ID"] = "2"; Type(Id, Id, 2); all.Add(tracker.MoveRow());
        values["ID"] = "3"; Type(Id, Id, 3); all.Add(tracker.Type(Name, Name, 4)); // 別の欄へ移っても印は残る
        Assert.Equal([("1", true), ("2", true), ("3", true)], all.Select(t => (t!.Value, t.NewCell)));
    }

    [Fact]
    public void セルの編集欄で候補を選ぶ矢印では区切らない()
    {
        Type(Cell, Id, 1);
        (values["ID"], opened) = ("tok", Id);
        Assert.Null(tracker.MoveRow());
        values["ID"] = "tokyo";
        Key(Id, 0x0D);
        Assert.Equal(["ID=tokyo@1"], log);
    }

    [Fact]
    public void 日本語入力の確定では_値が変わったときだけ残る()
    {
        values["ID"] = "既定";
        tracker.Confirm(Id, 1, false); // 打っていない
        Add(tracker.Flush());
        Type(Id, Id, 2);
        values["ID"] = "かんじ";
        Add(tracker.Flush());
        tracker.Confirm(Id, 3, false); Add(tracker.Flush());
        values["ID"] = "漢字";
        tracker.Confirm(Id, 4, false); Add(tracker.Flush());
        Assert.Equal(["ID=かんじ@2", "ID=漢字@4"], log);
    }

    [Fact]
    public void すぐ送信しても_変換を確定した時点の値が残る()
    {
        Type(Id, Id, 1);
        values["ID"] = "";
        Assert.Null(tracker.FlushComposition()); // 確定するまで値に入らないアプリ
        values["ID"] = "こんにちは";
        Add(tracker.FlushComposition()); tracker.Confirm(Id, 2, false);
        values["ID"] = ""; // 送信した
        Add(tracker.Flush());
        Type(Id with { Value = "" }, Id with { Value = "は" }, 3);
        Type(Id with { Value = "は" }, Id with { Value = "はい" }, 4);
        Add(tracker.FlushComposition()); // 送信して、もう空
        Assert.Equal(["ID=こんにちは@1", "ID=はい@3"], log);
        Type(Id, Id, 4);
        Assert.Null(tracker.FlushComposition());
        Assert.Null(tracker.Flush()); // 値を一度も読めないまま送信されても、空の入力にしない
    }

    [Fact]
    public void 送信して先に空になっても_押した時点の値が残る()
    {
        values["ID"] = "";
        Type(Id with { Value = "ab" }, Id with { Value = "abc" }, 1);
        Add(tracker.Flush(sent: true));
        Type(Id, Id with { Value = "a" }, 2); tracker.Erase(); // 自分で消した
        Add(tracker.Flush(sent: true));
        values.Remove("ID");
        Type(Id with { Value = "消えた欄" }, Name with { Value = "別の欄" }, 3);
        Add(tracker.Flush(sent: true));
        Assert.Equal(["ID=abc@1", "ID=@2", "ID=消えた欄@3"], log);
    }

    [Fact]
    public void 変換を取り消して空に戻ったら_空として残る()
    {
        Type(Id, Id, 1);
        values["ID"] = "あ";
        Add(tracker.Flush()); // 手を止めた
        values["ID"] = "";
        tracker.Confirm(Id, 2, cancel: true);
        Add(tracker.Flush());
        Assert.Equal(["ID=あ@1", "ID=@2"], log);
    }

    [Theory]
    [InlineData(true)] // 少しあとに空になる
    [InlineData(false)] // 選択されたまま残る
    public void Enterのあと同じ値を打ち直しても残る(bool clears)
    {
        values["ID"] = "1";
        Type(Id, Id, 1); Key(Id, 0x0D);
        if (clears) { tracker.Probe(Id with { Value = "" }, 1); }
        Type(Id, Id, Stopwatch.Frequency); Key(Id, 0x0D);
        Assert.Equal(["ID=1@1", "ID=1@" + Stopwatch.Frequency], log);
    }

    [Theory]
    [InlineData(0x0D, "", false)]
    [InlineData(0x0D, "ab", true)] // 送信がまだ済んでいない
    [InlineData(0x09, "", true)] // 離れると消える欄
    public void Enterで空になっても同じ欄にいれば_離れていない(int vk, string after, bool left)
    {
        values["ID"] = "ab";
        Type(Id, Id, 1); Key(Id, vk);
        Assert.Equal(left, tracker.Probe(Id with { Value = after }, 1));
        Assert.Equal(left, tracker.MaybeLeft(Id, 1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 送信したあとにEnterやEscを押しても_次の入力は別になる(bool cancel)
    {
        values["ID"] = "こんにちは"; Type(Id, Id, 1);
        Add(tracker.FlushComposition()); tracker.Confirm(Id, 2, false);
        values["ID"] = ""; Assert.Null(tracker.FlushComposition()); tracker.Confirm(Id, 3, false);
        tracker.Probe(Id with { Value = "" }, 4);
        if (!cancel) Assert.Null(tracker.FlushComposition());
        tracker.Confirm(Id, 5, cancel);
        Assert.Null(tracker.Flush()); // 手を止めた
        Assert.Null(tracker.MoveRow()); // 普通の欄は、表の編集欄とみなさない
        Type(Id with { Value = "" }, Id, 6);
        Assert.Null(tracker.MoveRow());
        values["ID"] = "はい";
        Assert.Equal(("はい", true), tracker.FlushComposition() is { } t ? (t.Value, t.NewCell) : default);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 送信したあとに離れたり_確定が遅れて値に入ったりしても_次の入力は別になる(bool leave)
    {
        values["ID"] = "こんにちは"; Type(Id, Id, 1);
        Add(tracker.FlushComposition());
        tracker.Probe(Id with { Value = "" }, 2);
        values["ID"] = "";
        if (leave) tracker.Leave(3); // 一時停止など、操作として残らないもの
        Type(Id with { Value = "" }, Id with { Value = "" }, Stopwatch.Frequency);
        Assert.Null(tracker.FlushComposition()); // まだ値に入っていない
        values["ID"] = "はい";
        Assert.Equal(("はい", true), tracker.FlushComposition() is { } t ? (t.Value, t.NewCell) : default);
        values["ID"] = "はいと"; Type(Id, Id, Stopwatch.Frequency + 1);
        Assert.False(tracker.Flush()?.NewCell); // 続きは1つにまとめる
    }

    [Fact]
    public void 遅れて空になってから離れても_次の入力は別になる()
    {
        values["ID"] = "こんにちは"; Type(Id, Id, 1);
        Add(tracker.FlushComposition()); tracker.Confirm(Id, 2, false);
        Assert.Null(tracker.FlushComposition()); // 送信
        tracker.Probe(Id with { Value = "こんにちは" }, 3); // まだ空になっていない
        values["ID"] = "";
        Assert.Null(tracker.Flush()); tracker.Leave(4); // 一時停止
        Type(Id with { Value = "" }, Id with { Value = "は" }, Stopwatch.Frequency);
        values["ID"] = "はい";
        Assert.Equal(("はい", true), tracker.FlushComposition() is { } t ? (t.Value, t.NewCell) : default);
    }

    [Theory]
    [InlineData(true)] // まだ編集欄が開いていない
    [InlineData(false)] // 処理するときの欄が分からない
    public void 次のセルの値を_前のセルの値として読まない(bool cell)
    {
        values["ID"] = "1"; Type(Cell, Id, 1);
        Add(tracker.FlushComposition()); tracker.Confirm(Id, 2, false);
        Assert.Null(tracker.FlushComposition());
        values["ID"] = "2";
        var next = Field("次のセル", input: false);
        Assert.Null(tracker.Type(next, cell ? next : null, 3));
    }

    [Theory]
    [InlineData(true)] // 編集欄を使い回す表
    [InlineData(false)]
    public void 日本語入力のままEnterで次のセルへ移っても_どちらも残る(bool reuse)
    {
        var next = reuse ? Id : Name;
        values["ID"] = "1"; Type(Cell, Id, 1);
        List<TypedInput?> all = [tracker.FlushComposition()];
        tracker.Confirm(Id, 2, false);
        Assert.Null(tracker.FlushComposition()); // 次のセルへ
        if (!reuse) values.Remove("ID");
        values[next.Id] = "2";
        all.Add(tracker.Type(Field("次のセル", input: false), next, 3));
        all.Add(tracker.FlushComposition());
        Assert.Equal([("ID", "1", true), (next.Id, "2", true)], all.OfType<TypedInput>().Select(t => (t.Field.Id, t.Value, t.NewCell)));
    }

    [Fact]
    public void 確定するまで値に入らない欄でも_確定したあとに確かめた値が残る()
    {
        values["ID"] = "a";
        Type(Id, Id, 1); Key(Id, 0x1B); // 同じ欄に残る
        Type(Id, Id, Stopwatch.Frequency);
        Add(tracker.FlushComposition()); tracker.Confirm(Id, Stopwatch.Frequency, false);
        values["ID"] = "a漢字";
        tracker.Probe(Id with { Value = "a漢字" }, Stopwatch.Frequency);
        Add(tracker.Flush());
        Assert.Equal("ID=a漢字@" + Stopwatch.Frequency, log[^1]);
    }

    [Theory]
    [InlineData(true)] // 少しあとに見る
    [InlineData(false)] // 次に打ったときに見る
    public void 日本語入力のまま続けて送信しても_別の入力になる(bool probe)
    {
        List<TypedInput?> all = [];
        void Enter() { all.Add(tracker.FlushComposition()); tracker.Confirm(Id, 9, false); }
        values["ID"] = "こんにちは"; Type(Id, Id, 1);
        Enter(); // 確定
        tracker.Probe(Id with { Value = "こんにちは" }, 2);
        values["ID"] = ""; Enter(); // 送信
        if (probe) tracker.Probe(Id with { Value = "" }, 3);
        Type(Id with { Value = "" }, Id with { Value = "h" }, 4);
        values["ID"] = "はい"; Enter();
        tracker.Confirm(Id, 5, cancel: true); // 送ったあとの Esc
        values["ID"] = ""; all.Add(tracker.Flush());
        Assert.Equal([("こんにちは", false), ("はい", true)], all.OfType<TypedInput>().Select(t => (t.Value, t.NewCell)));
    }

    [Fact]
    public void 手を止めずに変換を取り消して移っても_取り消した文字を残さない()
    {
        Type(Id, Id with { Value = "あ" }, 1);
        tracker.Confirm(Id, 2, cancel: true); tracker.Erase();
        values["ID"] = "";
        Assert.NotEqual("あ", tracker.Flush(sent: true)?.Value);
    }

    [Fact]
    public void 矢印で編集欄が消えても_見えた値が残る()
    {
        Type(Cell, Id with { Value = "100" }, 1);
        Assert.Equal("100", tracker.MoveRow()?.Value);
    }

    [Fact]
    public void 打たずに通り過ぎた欄でも_移動が済んでいれば離れたとみなさない()
    {
        FocusedField a = Id with { IsCached = false }, b = Name with { IsCached = false };
        tracker.Pass(a, 0x09, 0);
        tracker.Probe(a, 1); // まだ a にいる
        tracker.Pass(b, 0x09, 2); // Tab を押した欄として、次の欄が返る
        Assert.True(tracker.MaybeLeft(a, 3));
        Assert.False(tracker.MaybeLeft(b, 3));
        tracker.Probe(a, 3);
        tracker.Pass(b with { Window = 2 }, 0x09, 3); // あとから開いたダイアログ
        Assert.True(tracker.MaybeLeft(b, 3));
        tracker.Pass(b, 0x09, 4); // 間に見えていなければ、決めつけない
        Assert.True(tracker.MaybeLeft(b, 5));
    }

    [Fact]
    public void Escのあとは_すぐ離れていないとみなす()
    {
        Type(Id, Id, 1); Key(Id, 0x1B);
        Assert.True(tracker.MaybeLeft(Id, 1));
        Assert.False(tracker.MaybeLeft(Id, Stopwatch.Frequency));
    }

    [Fact]
    public void 打った時点の古い値では_離れたときの値を覚え直さない()
    {
        values["ID"] = "tanaka";
        Type(Id, Id, 1); Key(Id);
        Type(Id with { Value = "tan" }, Id, 2);
        Add(tracker.Flush());
        Assert.Equal(["ID=tanaka@1"], log);
    }

    [Fact]
    public void 送信してすぐ打っても_空になっていれば離れていない()
    {
        values["ID"] = ""; // 処理するころには、もう空
        Type(Id, Id with { Value = "ab" }, 1);
        Add(tracker.Flush(sent: true)); tracker.Pass(Id with { Value = "" }, 0x0D, 0);
        Assert.Equal(["ID=ab@1"], log);
        Type(Id with { Value = "" }, Id, 2);
        Assert.False(tracker.MaybeLeft(Id, 2));
    }

    [Theory]
    [InlineData(0x0D, "abc", "d", true)]
    [InlineData(0x0D, "abc", "de", true)]
    [InlineData(0x0D, "abc", "abc", false)] // まだ前の値
    [InlineData(0x0D, "tan", "tanaka", false)] // 前に打った分が遅れて届いた
    [InlineData(0x0D, "d", "d", false)]
    [InlineData(0x09, "abc", "d", false)]
    public void Enterのあと値が打ち直した文字になれば_離れていない(int vk, string before, string after, bool expected)
    {
        values["ID"] = before;
        Type(Id, Id, 1); Add(tracker.Flush());
        tracker.Pass(Id, vk, 0);
        Assert.Equal(expected, tracker.Retyped(Id with { Value = after }, "DE"));
        Assert.Equal(!expected, tracker.MaybeLeft(Id, 1));
    }

    [Fact]
    public void 続けてTabを押す速さに移動が追いついていれば_次の欄を離れたとみなさない()
    {
        var next = Name with { IsCached = false };
        Type(Id, Id, 1);
        Key(next); // Tab を押した欄として、次の欄が返る
        Assert.False(tracker.MaybeLeft(next, 1));
        Assert.True(tracker.MaybeLeft(Id, 1));
    }

    [Fact]
    public void 離れる途中の候補の項目が見えても_まだ離れる途中とみなす()
    {
        Type(Id, Id, 1); Key(Id);
        Type(Option, Option, 2);
        Assert.True(tracker.IsLeaving(Id, 3));
    }
}
