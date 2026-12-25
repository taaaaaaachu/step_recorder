namespace StepRecorder.Core;

/// <summary>終わらないことがある後始末を、1 つずつ別のスレッドで行う。</summary>
public sealed class BackgroundClose
{
    readonly List<Task> closing = [];

    public void Start(Action close)
    {
        closing.RemoveAll(t => t.IsCompleted);
        closing.Add(Task.Factory.StartNew(() => { try { close(); } catch (Exception) { } }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
    }

    /// <summary>始めた後始末が終わるのを limit まで待つ。すべて終わったかを返す。</summary>
    public bool Wait(TimeSpan limit) => Task.WaitAll([.. closing], limit);
}
