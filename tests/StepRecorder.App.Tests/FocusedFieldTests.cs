namespace StepRecorder.App.Tests;

public class FocusedFieldTests
{
    static FocusedField Field(string id, bool password = false) => new(null!, password, id);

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
}
