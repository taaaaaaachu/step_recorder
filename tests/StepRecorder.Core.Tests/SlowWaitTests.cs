namespace StepRecorder.Core.Tests;

public class SlowWaitTests
{
    [Fact]
    public void 長くかかっている間に_何を待っているかと様子を知らせる()
    {
        using var reported = new ManualResetEventSlim();
        var text = "";
        SlowWait.Run("書き終え", () => Assert.True(reported.Wait(5000), "知らせが来ない"),
            t => { text = t; reported.Set(); }, () => "残り 3", TimeSpan.FromMilliseconds(20));
        Assert.Contains("書き終え", text);
        Assert.Contains("残り 3", text);
    }

    [Fact]
    public void すぐ終われば知らせず_例外はそのまま伝える()
    {
        var count = 0;
        SlowWait.Run("速い", () => { }, _ => count++);
        Assert.Throws<InvalidOperationException>(() => SlowWait.Run("失敗", () => throw new InvalidOperationException(), _ => count++));
        Assert.Equal(0, count);
    }
}
