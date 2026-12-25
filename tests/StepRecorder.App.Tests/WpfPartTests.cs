using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace StepRecorder.App.Tests;

/// <summary>アプリを起動せずに確かめられる、WPF の部品。</summary>
public class WpfPartTests
{
    static void OnSta(Action test)
    {
        ExceptionDispatchInfo? error = null;
        var t = new Thread(() => { try { test(); } catch (Exception e) { error = ExceptionDispatchInfo.Capture(e); } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        Assert.True(t.Join(20000), "終わらない");
        error?.Throw();
    }

    [DesktopFact]
    public void ステップを切り替えたあとのCtrlZで_前のステップの文章に戻らない() => OnSta(() =>
    {
        var box = new TextBox();
        var window = new Window { Content = box, Width = 300, Height = 200, ShowActivated = false };
        window.Show();
        box.Text = "A の説明";
        box.Text = "B の説明";
        Assert.True(box.CanUndo); // 代入しただけでは、前の文章に戻れてしまう
        EditorWindow.SetText(box, "A の説明");
        EditorWindow.SetText(box, "B の説明");
        Assert.False(box.CanUndo);
        box.Undo();
        Assert.Equal("B の説明", box.Text);
        box.SelectedText = "続き"; // 打った分は戻せる
        Assert.True(box.CanUndo);
        box.Undo();
        Assert.Equal("B の説明", box.Text);
        window.Close();
    });

    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint hwnd);

    [DesktopFact]
    public void 進み具合を出している間はほかのウィンドウを操作できず_例外は呼び出し元に届く() => OnSta(() =>
    {
        var owner = new Window { Width = 300, Height = 200, ShowActivated = false };
        owner.Show();
        var hwnd = new WindowInteropHelper(owner).Handle;
        var enabled = true;
        new ProgressWindow("テスト", "処理中", owner).ShowWhile(async () => { await Task.Delay(100); enabled = IsWindowEnabled(hwnd); });
        Assert.False(enabled);
        Assert.True(IsWindowEnabled(hwnd));
        Assert.Throws<InvalidOperationException>(() => new ProgressWindow("テスト", "処理中", owner).ShowWhile(() => throw new InvalidOperationException()));
        owner.Close();
    });
}
