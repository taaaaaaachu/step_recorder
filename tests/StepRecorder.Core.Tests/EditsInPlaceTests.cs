namespace StepRecorder.Core.Tests;

public class EditsInPlaceTests
{
    [Theory]
    [InlineData('A', true, false, false, true)]
    [InlineData('V', true, false, false, true)]
    [InlineData(0x08, true, false, false, true)] // Ctrl+Backspace
    [InlineData(0x2E, true, false, false, true)] // Ctrl+Delete
    [InlineData(0x25, true, false, false, true)] // Ctrl+←
    [InlineData(0x23, true, false, false, true)] // Ctrl+End
    [InlineData(0x22, true, false, false, false)] // Ctrl+PageDown(タブの切り替え)
    [InlineData(0x25, false, true, false, false)] // Alt+←
    [InlineData(0x09, true, false, false, false)] // Ctrl+Tab
    [InlineData('S', true, false, false, false)]
    [InlineData('A', true, true, false, false)]
    [InlineData('V', false, false, true, false)] // Win+V
    [InlineData(0x0D, false, false, false, false)]
    public void 欄の中を編集するだけの組み合わせを見分ける(int vk, bool ctrl, bool alt, bool win, bool expected) =>
        Assert.Equal(expected, KeyClassifier.EditsInPlace(vk, ctrl, alt, win, imeOpen: false));

    [Fact]
    public void ファンクションキーは_日本語入力中の変換だけ欄の中の編集とみなす()
    {
        Assert.True(KeyClassifier.EditsInPlace(0x76, false, false, false, imeOpen: true)); // F7
        Assert.False(KeyClassifier.EditsInPlace(0x76, false, false, false, imeOpen: false));
        Assert.False(KeyClassifier.EditsInPlace(0x74, false, false, false, imeOpen: true)); // F5
        Assert.False(KeyClassifier.EditsInPlace(0x09, false, false, false, imeOpen: true)); // Tab
    }
}
