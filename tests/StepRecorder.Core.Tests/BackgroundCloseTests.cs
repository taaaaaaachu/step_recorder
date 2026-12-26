using StepRecorder.Core;

namespace StepRecorder.Core.Tests;

public class BackgroundCloseTests
{
    [Fact]
    public void 終わらない後始末があっても_待つのは決めた時間まで()
    {
        var closing = new BackgroundClose();
        Assert.True(closing.Wait(TimeSpan.Zero));
        var closed = false;
        closing.Start(() => throw new InvalidOperationException()); // 失敗してもほかを妨げない
        closing.Start(() => closed = true);
        Assert.True(closing.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(closed);
        using var forever = new ManualResetEventSlim();
        closing.Start(forever.Wait);
        Assert.False(closing.Wait(TimeSpan.FromMilliseconds(100)));
        forever.Set();
        Assert.True(closing.Wait(TimeSpan.FromSeconds(10)));
    }
}
