namespace StepRecorder.Core.Tests;

public class SeekBarMathTests
{
    [Fact]
    public void 操作の多い所ほど高く_範囲の外は数えない()
    {
        Assert.Equal([1, 0, 0.5], SeekBarMath.Density([0, 0.1, 0.2, 0.9, 2.5, -1, 3.5], 0, 3, 1).Select(v => Math.Round(v, 6)));
        Assert.Equal([0, 1], SeekBarMath.Density([2], 0, 2, 1)); // 終わりちょうどは最後の区切り
        Assert.Equal([0, 0], SeekBarMath.Density([], 0, 2, 1));
        Assert.Empty(SeekBarMath.Density([1], 0, 0, 1));
        Assert.Empty(SeekBarMath.Density([1], 0, 1, 0));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0.5, 0)]
    [InlineData(1, 0.5)]
    [InlineData(1.5, 1)]
    [InlineData(9, 1)]
    public void 波形は区切りの中央どうしをつなぐ(double at, double expected) => Assert.Equal(expected, SeekBarMath.Sample([0, 1], at), 6);

    [Fact]
    public void 続く同じ画面は1つの区間になる()
    {
        Assert.Equal([new("A", 0, 3), new("B", 3, 5), new("A", 5, 10)], SeekBarMath.Chapters([(1, "A"), (2, "A"), (3, "B"), (5, "A")], 0, 10));
        Assert.Equal([new("", 0, 10)], SeekBarMath.Chapters([], 0, 10));
        Assert.Equal([new("A", 0, 4), new("C", 4, 10)], SeekBarMath.Chapters([(1, "A"), (4, "B"), (4, "C")], 0, 10)); // 同じ時刻なら後の方
        Assert.Equal([new("B", 0, 10)], SeekBarMath.Chapters([(0, "A"), (0, "B")], 0, 10));
    }

    [Fact]
    public void 重なる目印はまとめる()
    {
        Assert.Equal([new(0, 1), new(1, 3), new(4, 1)], SeekBarMath.Clusters([0, 30, 40, 60, 90], 23, 46));
        Assert.Empty(SeekBarMath.Clusters([], 23, 46));
    }

    [Fact]
    public void 近くの目印に吸い付く()
    {
        Assert.Equal(2, SeekBarMath.Snap(2.1, [1, 2, 2.3], 0.2));
        Assert.Equal(2.5, SeekBarMath.Snap(2.5, [1, 2], 0.2));
    }
}
