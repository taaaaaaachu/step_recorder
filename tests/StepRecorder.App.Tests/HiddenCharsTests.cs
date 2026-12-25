namespace StepRecorder.App.Tests;

public class HiddenCharsTests
{
    static readonly FocusedField Mail = new(null!, false, "1", true), Name = new(null!, false, "2", true), Pin = new(null!, true, "3", true);
    readonly HiddenChars hidden = new();
    string shown = "";

    void Hide(FocusedField f, string c) => hidden.Add(f, () => shown += c);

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
        Hide(Pin, "z");
        Assert.False(hidden.Settle(Pin));
        Hide(Name with { Id = "" }, "w");
        Assert.False(hidden.Settle(Name with { Id = "" }));
        Assert.Equal("", shown);
    }
}
