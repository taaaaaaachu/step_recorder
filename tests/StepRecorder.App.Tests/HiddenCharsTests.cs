namespace StepRecorder.App.Tests;

public class HiddenCharsTests
{
    static readonly FocusedField Mail = new(null!, false, "1", true), Name = new(null!, false, "2", true), Pin = new(null!, true, "3", true);
    readonly HiddenChars hidden = new();
    string shown = "";

    void Hide(FocusedField f, string c, bool left = false) => hidden.Add(f, c, left, () => shown += c);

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
        Assert.True(hidden.SettleBy("abC"));
        Assert.Equal("c", shown);
        Hide(Mail, "x");
        Assert.False(hidden.SettleBy("abc"));
        Assert.NotNull(hidden.Field); // まだ分からないだけなので、次の機会を待つ
        Hide(Mail, "a", left: true); // 前の欄の値は、遅れて届いたり書式で変わったりする
        Assert.False(hidden.SettleBy("abc"));
        Assert.Equal("c", shown);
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
}
