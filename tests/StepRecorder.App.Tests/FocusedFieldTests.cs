namespace StepRecorder.App.Tests;

public class FocusedFieldTests
{
    static FocusedField Field(string id, bool password = false, bool input = true) => new(null!, password, id, input);

    [Fact]
    public void 同じ普通の欄だと分かったときだけ_打った文字を伏せない()
    {
        Assert.False(FocusedField.Hides(Field("1"), Field("1")));
        Assert.True(FocusedField.Hides(Field("2", password: true), Field("3"))); // 打ってすぐ次の欄へ移った
        Assert.True(FocusedField.Hides(Field("1"), Field("2", password: true))); // Tab の処理が済む前に打った
        Assert.True(FocusedField.Hides(Field("1"), Field("3"))); // 間にパスワード欄を通ったかもしれない
        Assert.True(FocusedField.Hides(null, Field("1")));
        Assert.True(FocusedField.Hides(Field("1"), null));
    }

    [Fact]
    public void セルが編集欄に変わったり_候補の項目に移ったりしただけなら伏せない()
    {
        Assert.False(FocusedField.Hides(Field("1", input: false), Field("2")));
        Assert.False(FocusedField.Hides(Field("1"), Field("2", input: false)));
        Assert.True(FocusedField.Hides(Field("1", input: false), Field("2", password: true)));
        Assert.True(FocusedField.Hides(Field("1", password: true), Field("2", input: false)));
    }

    [Fact]
    public void ボタンの上のSpaceと_項目の上のDeleteだけを_操作とみなす()
    {
        var button = Field("1", input: false) with { IsButton = true };
        var item = Field("1", input: false) with { IsItem = true };
        Assert.Equal([true, false, false, true, false, false], new[] { (button, 0x20), (button, 0x2E), (item, 0x20), (item, 0x2E), (Field("1"), 0x20), (Field("1"), 0x2E) }.Select(x => x.Item1.IsOperatedBy(x.Item2)));
    }

    [Fact]
    public void 中の部品が見えないアプリでは伏せる()
    {
        var window = Field("1", input: false) with { IsUnknown = true };
        Assert.True(FocusedField.Hides(window, window));
        Assert.True(FocusedField.Hides(window, Field("2")));
    }

    [Fact]
    public void Idが取れなければ_別の欄とはみなさない()
    {
        Assert.True(Field("1").Differs(Field("2")));
        Assert.False(Field("1").Differs(Field("1")));
        Assert.False(Field("").Differs(Field("2")));
    }
}
