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
    public void 表のセルは打つと編集欄に変わるので_欄が変わっても伏せない()
    {
        Assert.False(FocusedField.Hides(Field("1", input: false), Field("2")));
        Assert.True(FocusedField.Hides(Field("1", input: false), Field("2", password: true)));
    }

    [Fact]
    public void 打ち始めた欄は_押した直後の欄に入っていなければ次の欄()
    {
        FocusedField a = Field("1"), b = Field("2"), cell = Field("3", input: false), password = Field("4", password: true);
        Assert.Same(a, FocusedField.Started(a, b, () => false)); // 打ってすぐ次の欄へ移った
        Assert.Same(b, FocusedField.Started(a, b, () => true)); // Tab の処理が済む前に打った
        Assert.Same(b, FocusedField.Started(cell, b, () => false));
        Assert.Same(a, FocusedField.Started(a, cell, () => true)); // 入力欄でない所へは移さない
        Assert.Same(password, FocusedField.Started(password, b, () => true)); // 値は伏せ字で、変わったか分からない
        Assert.Same(a, FocusedField.Started(a, null, () => true));
        Assert.Null(FocusedField.Started(null, b, () => true));
    }

    [Fact]
    public void Idが取れなければ_別の欄とはみなさない()
    {
        Assert.True(Field("1").Differs(Field("2")));
        Assert.False(Field("1").Differs(Field("1")));
        Assert.False(Field("").Differs(Field("2")));
    }
}
