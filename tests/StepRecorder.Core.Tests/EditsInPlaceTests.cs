namespace StepRecorder.Core.Tests;

public class EditsInPlaceTests
{
    [Theory]
    [InlineData('A', true, false, false, true)]
    [InlineData('V', true, false, false, true)]
    [InlineData(0x08, true, false, false, true)] // Ctrl+Backspace
    [InlineData(0x2E, true, false, false, true)] // Ctrl+Delete
    [InlineData(0x09, true, false, false, false)] // Ctrl+Tab
    [InlineData('S', true, false, false, false)]
    [InlineData('A', true, true, false, false)]
    [InlineData('V', false, false, true, false)] // Win+V
    [InlineData(0x0D, false, false, false, false)]
    public void 欄の中を編集するだけの組み合わせを見分ける(int vk, bool ctrl, bool alt, bool win, bool expected) =>
        Assert.Equal(expected, KeyClassifier.EditsInPlace(vk, ctrl, alt, win));
}
