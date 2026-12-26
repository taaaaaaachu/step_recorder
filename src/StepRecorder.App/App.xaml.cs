using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using StepRecorder.Core;
using Velopack;
using Velopack.Locators;

namespace StepRecorder.App;

/// <summary>Windows の終了で失うものを持つことがあるウィンドウ。</summary>
interface ISessionGuard
{
    /// <summary>待ってもらう理由。無ければ null。</summary>
    string? HoldSession();
}

public partial class App : Application
{
    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build().Run(); // インストール・更新時のフック。通常起動ならすぐ戻る
        // portable 版は設定と書き出しの作業フォルダも展開フォルダに置く(本体のある current フォルダは更新で入れ替わる)
        if (VelopackLocator.Current is { IsPortable: true, RootAppDir: { } root })
        {
            Settings.DefaultPath = Path.Combine(root, "settings.json");
            Export.WorkRoot = root;
        }
        var app = new App();
        app.InitializeComponent();
        ComponentDispatcher.ThreadPreprocessMessage += SwitchImeByLangKey;
        var main = new MainWindow();
        app.MainWindow = main;
        // StepRecorder.exe <記録フォルダ> なら開始画面を出さずに編集画面を開く
        if (args is [var dir, ..] && File.Exists(Path.Combine(dir, SessionStore.FileName)))
            app.Dispatcher.BeginInvoke(() => main.OpenSession(Path.GetFullPath(dir))); // 開くのは非同期なので、Dispatcher が動き出してから
        else
            main.Show();
        app.Run();
    }

    /// <summary>サインアウトやシャットダウン。失うものがあるウィンドウがあれば、理由を出して待ってもらう(取り消さないと、閉じる確認の答えを待たずに終わる)。</summary>
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        foreach (var window in Windows.OfType<Window>().ToList())
        {
            if (window is not ISessionGuard guard) continue;
            var hwnd = new WindowInteropHelper(window).Handle;
            Native.ShutdownBlockReasonDestroy(hwnd);
            if (guard.HoldSession() is not { } reason) continue;
            Native.ShutdownBlockReasonCreate(hwnd, reason);
            e.Cancel = true;
        }
        base.OnSessionEnding(e);
    }

    /// <summary>
    /// WPF の TextBox では、キーボードの LANG1/LANG2(IME オン/オフ)が IME に効かないので、自分で切り替える。
    /// VK_IME_ON/OFF は WPF の Key に無く KeyEventArgs では見分けられないため、メッセージの段階で拾う。
    /// IME を使わない欄(ショートカットキー欄など)は除く。
    /// </summary>
    static void SwitchImeByLangKey(ref MSG msg, ref bool handled)
    {
        const int WM_KEYDOWN = 0x0100;
        if (handled || msg.message != WM_KEYDOWN || ImeKeys.OpenState((int)msg.wParam) is not { } open) return;
        if (Keyboard.FocusedElement is not TextBox box || !InputMethod.GetIsInputMethodEnabled(box)) return;
        Native.SetImeOpen(msg.hwnd, open);
        handled = true;
    }
}
