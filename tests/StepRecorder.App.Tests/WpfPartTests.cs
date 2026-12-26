using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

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

    [DesktopFact]
    public void WPFの表のセルは_見えない部品とみなさない() => OnSta(() =>
    {
        var grid = new DataGrid { ItemsSource = new[] { new { 数量 = "1" } } };
        var window = new Window { Content = grid, Width = 300, Height = 200, ShowActivated = false };
        window.Show();
        var hwnd = new WindowInteropHelper(window).Handle;
        var frame = new DispatcherFrame();
        var find = Task.Run(() =>
        {
            AutomationElement Child(System.Windows.Automation.Condition c) => AutomationElement.FromHandle(hwnd).FindFirst(TreeScope.Subtree, c);
            return (Cell: Uia.Describe(Child(new PropertyCondition(AutomationElement.ClassNameProperty, "DataGridCell"))), Window: Uia.Describe(Child(System.Windows.Automation.Condition.TrueCondition)));
        });
        find.ContinueWith(_ => frame.Continue = false);
        Dispatcher.PushFrame(frame);
        window.Close();
        Assert.Equal((false, false, false), (find.Result.Cell.IsUnknown, find.Result.Cell.IsInput, find.Result.Cell.IsCached));
        Assert.True(find.Result.Window.IsUnknown);
    });

    [DesktopFact]
    public void ボタンと一覧の項目を_文字を打つ部品と見分ける() => OnSta(() =>
    {
        var panel = new StackPanel();
        panel.Children.Add(new CheckBox { Content = "選ぶ" });
        panel.Children.Add(new ListBox { Items = { "項目" } });
        panel.Children.Add(new TextBox());
        panel.Children.Add(new DataGrid { ItemsSource = new[] { new { 数量 = "1" } }, Height = 80 });
        var window = new Window { Content = panel, Width = 300, Height = 300, ShowActivated = false };
        window.Show();
        var hwnd = new WindowInteropHelper(window).Handle;
        var frame = new DispatcherFrame();
        var find = Task.Run(() => new[] { "CheckBox", "ListBoxItem", "TextBox", "DataGridCell" }.Select(name =>
            Uia.Describe(AutomationElement.FromHandle(hwnd).FindFirst(TreeScope.Subtree, new PropertyCondition(AutomationElement.ClassNameProperty, name)))).Select(f => (f.IsButton, f.IsItem)).ToArray());
        find.ContinueWith(_ => frame.Continue = false);
        Dispatcher.PushFrame(frame);
        window.Close();
        Assert.Equal([(true, false), (false, true), (false, false), (false, false)], find.Result);
    });

    [DesktopFact]
    public void 題の無いメニューなどの画面名は_持ち主のウィンドウにする() => OnSta(() =>
    {
        var owner = new Window { Title = "受注入力", Width = 300, Height = 200, ShowActivated = false };
        owner.Show();
        var popup = new Window { Title = "", Owner = owner, Width = 100, Height = 100, WindowStyle = WindowStyle.None, ShowActivated = false };
        popup.Show();
        var target = new AppTarget(System.Diagnostics.Process.GetCurrentProcess());
        Assert.Equal("受注入力", target.Describe(new WindowInteropHelper(popup).Handle).Title);
        popup.Title = "確認";
        Assert.Equal("確認", target.Describe(new WindowInteropHelper(popup).Handle).Title);
        owner.Close();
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
