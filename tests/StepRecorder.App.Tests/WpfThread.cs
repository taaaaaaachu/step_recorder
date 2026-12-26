using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;

namespace StepRecorder.App.Tests;

/// <summary>
/// アプリの見た目を読み込んだ、テスト用の画面のスレッド。Application はプロセスに 1 つしか作れず、
/// 作ったあとはほかのスレッドで部品を作ると落ちることがあるので、WPF の部品はすべてここで作る。
/// </summary>
static class WpfThread
{
    static readonly Lazy<Dispatcher> ui = new(() =>
    {
        using var ready = new ManualResetEventSlim();
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            var app = new App();
            app.InitializeComponent();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true, Name = "wpf-tests" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(ready.Wait(20000), "画面のスレッドが始まらない");
        return dispatcher!;
    });

    public static Dispatcher Dispatcher => ui.Value;

    /// <summary>test を動かし、終わるまで待つ。中の例外はそのまま投げる。</summary>
    public static void Run(Action test)
    {
        ExceptionDispatchInfo? error = null;
        var done = ui.Value.InvokeAsync(() => { try { test(); } catch (Exception e) { error = ExceptionDispatchInfo.Capture(e); } });
        Assert.True(done.Task.Wait(60000), "終わらない");
        error?.Throw();
    }
}
