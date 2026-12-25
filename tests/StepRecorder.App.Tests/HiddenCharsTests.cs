namespace StepRecorder.App.Tests;

public class HiddenCharsTests
{
    static readonly FocusedField Mail = new(null!, false, "1", true), Name = new(null!, false, "2", true), Pin = new(null!, true, "3", true);
    readonly HiddenChars hidden = new();
    string shown = "";

    void Hide(FocusedField f, string c, bool left = false, bool ime = false, string? value = null) => hidden.Add(f, c, left, ime, () => value, () => shown += c);

    [Fact]
    public void 同じ欄に落ち着いていれば戻す()
    {
        Hide(Mail, "a"); Hide(Mail, "b");
        Assert.True(hidden.Settle(Mail));
        Assert.Equal("ab", shown);
        Assert.False(hidden.Settle(Mail)); // 戻すのは一度だけ
    }

    [Fact]
    public void 別の欄が見えたら_あとで元の欄に戻っても伏せたまま()
    {
        Hide(Mail, "x");
        Assert.False(hidden.Settle(Pin));
        Assert.False(hidden.Settle(Mail));
        Hide(Mail, "y");
        hidden.Discard();
        Assert.False(hidden.Settle(Mail));
        Hide(Name with { Id = "" }, "w");
        Assert.False(hidden.Settle(Name with { Id = "" }));
        Assert.Null(hidden.Field);
        Assert.Equal("", shown);
    }

    [Fact]
    public void 欄を調べ終える前に次へ移っても_欄の値にあれば戻す()
    {
        Hide(Mail, "c");
        Assert.False(hidden.Prove(null));
        Assert.True(hidden.Prove("abc"));
        Assert.Equal("c", shown);
    }

    [Theory]
    [InlineData("ab", "ab", false)] // 固まったアプリで、次のパスワード欄に入る
    [InlineData("1000", "1,000", false)] // 離れると書式が変わる
    [InlineData("a", "ab", false)] // 値が遅れて届く
    [InlineData("xy", "xy", false)] // 前からあった文字
    [InlineData("a", "axy", true)] // 離れていなかった
    [InlineData("", "XY", true)] // CapsLock
    [InlineData("1xy", "1xyxy", true)] // 前と同じ並びを続けて打った
    [InlineData(null, "xy", false)]
    public void 離れたあとに打った文字は_値に現れたときだけ戻す(string? before, string after, bool expected)
    {
        Hide(Mail, "x", left: true, value: before); Hide(Mail, "y", left: true, value: after);
        Assert.Equal(expected, hidden.Prove(after));
        Assert.Equal(expected ? "xy" : "", shown);
    }

    [Fact]
    public void セルが編集欄に変わったら戻す()
    {
        Hide(Name with { IsInput = false }, "1", left: true);
        Assert.False(hidden.Settle(Pin));
        Hide(Name with { IsInput = false }, "2", left: true);
        Assert.True(hidden.Settle(Mail));
        Assert.Equal("2", shown);
    }

    [Fact]
    public void 伏せた文字が無いときのキーは_次の文字に影響しない()
    {
        hidden.Break(); hidden.Back();
        Hide(Mail, "a", left: true, value: "");
        Assert.True(hidden.Prove("a"));
    }

    [Fact]
    public void 日本語入力なら_値の日本語が変わったときに戻す()
    {
        Hide(Mail, "k", left: true, ime: true, value: "1000"); Hide(Mail, "a", left: true, ime: true);
        Assert.False(hidden.Prove("1,000"));
        Assert.True(hidden.Prove("1000か"));
        Assert.Equal("ka", shown);
    }

    [Fact]
    public void 消して打ち直しても値と比べ_カーソルを動かしたら伏せたまま()
    {
        Hide(Mail, "x", left: true, value: ""); Hide(Mail, "z", left: true); hidden.Back(); Hide(Mail, "y", left: true);
        Assert.True(hidden.Prove("xy"));
        Assert.Equal("xzy", shown);
        Hide(Mail, "p", left: true, value: ""); hidden.Break(); Hide(Mail, "q", left: true);
        Assert.False(hidden.Prove("pq"));
    }
}
