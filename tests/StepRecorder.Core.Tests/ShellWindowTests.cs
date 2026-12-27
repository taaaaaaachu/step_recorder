using StepRecorder.Core;

namespace StepRecorder.Core.Tests;

public class ShellWindowTests
{
    [Theory]
    [InlineData("Shell_TrayWnd", true)]
    [InlineData("Shell_SecondaryTrayWnd", true)]
    [InlineData("Progman", true)]
    [InlineData("WorkerW", true)]
    [InlineData("XamlExplorerHostIslandWindow_WASDK", true)]
    [InlineData("Shell_InputSwitchTopLevelWindow", true)]
    [InlineData("LauncherTipWnd", true)]
    [InlineData("CabinetWClass", false)] // フォルダー
    [InlineData("#32770", false)] // コピーの確認などのダイアログ
    [InlineData("#32768", false)] // メニュー
    public void タスクバーとデスクトップだけを見分ける(string className, bool expected) => Assert.Equal(expected, ShellWindow.Is(className));

    [Theory]
    [InlineData("CabinetWClass", true)]
    [InlineData("OperationStatusWindow", false)] // コピーの進行状況
    [InlineData("#32770", false)]
    [InlineData("Progman", false)]
    public void フォルダーを見分ける(string className, bool expected) => Assert.Equal(expected, ShellWindow.IsFolder(className));

    [Theory]
    [InlineData(@"C:\Windows\explorer.exe", true)]
    [InlineData(@"C:\WINDOWS\Explorer.EXE", true)]
    [InlineData(@"C:\app\myexplorer.exe", false)]
    public void Explorerのexeを見分ける(string path, bool expected) => Assert.Equal(expected, ShellWindow.IsHost(path));
}
