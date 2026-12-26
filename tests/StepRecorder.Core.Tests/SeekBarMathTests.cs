namespace StepRecorder.Core.Tests;

public class SeekBarMathTests
{
    [Fact]
    public void 近くの目印に吸い付く()
    {
        Assert.Equal(2, SeekBarMath.Snap(2.1, [1, 2, 2.3], 0.2));
        Assert.Equal(2.5, SeekBarMath.Snap(2.5, [1, 2], 0.2));
    }
}
