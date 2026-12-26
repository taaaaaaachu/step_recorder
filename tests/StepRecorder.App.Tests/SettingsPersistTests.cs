using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using StepRecorder.Core;
using static StepRecorder.App.Tests.Desktop;

namespace StepRecorder.App.Tests;

/// <summary>設定の保存。利用者の settings.json に触らないよう、子プロセスの USERPROFILE を一時フォルダに逃がす。入力は送らない。</summary>
public sealed class SettingsPersistTests : IDisposable
{
    readonly string profile = Path.Combine(Path.GetTempPath(), "sr-profile-" + Guid.NewGuid());
    Process? app;

    public void Dispose()
    {
        Close(app, "開く:", "設定を保存できませんでした", "ホットキーを登録できませんでした"); // 最後に出す、記録を開く画面(出る前に終わることもある)
        if (Directory.Exists(profile)) Directory.Delete(profile, true);
    }

    [DesktopFact]
    public void 起動したときに設定を読めなければ_閉じるときに既定値で上書きしない()
    {
        var path = Path.Combine(profile, @"AppData\Roaming\step_recorder\settings.json");
        MakeProfile(profile, new Settings { OutputDir = profile, AutoUpdate = false, Fps = 60 });
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) app = Open(AppExe, profile: profile);
        Assert.NotEqual(profile, ValueOf(app.MainWindowHandle, "OutputDir"));
        app.CloseMainWindow();
        Assert.True(app.WaitForExit(5000), "閉じない");
        Assert.Equal((profile, 60), (Settings.Load(path).OutputDir, Settings.Load(path).Fps));
    }

    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint hwnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint hwnd, int id);

    [DesktopFact]
    public void 記録を始める前の知らせの間にWindowsが終了しても_落ちない()
    {
        var output = Path.Combine(profile, "records");
        MakeProfile(profile, new Settings
        {
            OutputDir = output, AutoUpdate = false, DefaultMode = RecordMode.Manual,
            HotkeyCapture = "Ctrl+Alt+Shift+F20", HotkeyPause = "Ctrl+Alt+Shift+F21", HotkeyStop = "Ctrl+Alt+Shift+F22", HotkeyClip = "Ctrl+Alt+Shift+F23",
        });
        Assert.True(RegisterHotKey(0, 1, 7, 0x83)); // Ctrl+Alt+Shift+F20 をふさぐ
        var sample = Open(SampleExe);
        try
        {
            app = Open(AppExe, profile: profile);
            var main = app.MainWindowHandle;
            Choose(Find(main, "Targets"), name => name.StartsWith("SampleTarget"));
            var start = (InvokePattern)Find(main, new PropertyCondition(AutomationElement.NameProperty, "記録開始")).GetCurrentPattern(InvokePattern.Pattern);
            _ = Task.Run(start.Invoke);
            AutomationElement? notice = null;
            Assert.True(Until(() => (notice = AutomationElement.RootElement.FindFirst(TreeScope.Children, new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty, app.Id), new PropertyCondition(AutomationElement.ClassNameProperty, "#32770")))) != null), "知らせが出ない");
            Wait(500); // 見張り(DialogWatch)が文言を読み終えるまで
            AskToEndSession(app);
            Assert.True(Until(() => !IsWindow(main)), "ウィンドウを閉じ始めない");
            Wait(300);
            try { ((WindowPattern)notice!.GetCurrentPattern(WindowPattern.Pattern)).Close(); } // 閉じるまで、アプリの終わりの処理が進まない
            catch (ElementNotAvailableException) { }
            Assert.True(app.WaitForExit(8000), "終わらない");
            Assert.Equal(0, app.ExitCode); // 落ちたのではない
            Assert.Empty(Directory.GetDirectories(output));
        }
        finally
        {
            UnregisterHotKey(0, 1);
            Close(sample);
        }
    }

    [DesktopFact]
    public void 設定を書けなくても_知らせて続ける()
    {
        var path = Path.Combine(profile, @"AppData\Roaming\step_recorder\settings.json");
        MakeProfile(profile, new Settings { OutputDir = profile, AutoUpdate = false, Fps = 30 });
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            app = Open(AppExe, profile: profile);
            var main = app.MainWindowHandle;
            Assert.Equal(profile, ValueOf(main, "OutputDir"));
            var open = (InvokePattern)Find(main, new PropertyCondition(AutomationElement.NameProperty, "記録を開く...")).GetCurrentPattern(InvokePattern.Pattern);
            _ = Task.Run(open.Invoke); // 知らせが出ている間は返らないことがある
            AutomationElement? Dialog(bool notice) => Shown() is { } d && notice == (d.FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)) is { } t
                && t.Current.Name.Contains("設定を保存できませんでした")) ? d : null;
            AutomationElement? Shown() => AutomationElement.RootElement.FindFirst(TreeScope.Children, new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty, app.Id), new PropertyCondition(AutomationElement.ClassNameProperty, "#32770")))
                ?? AutomationElement.FromHandle(main).FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, "#32770"));
            foreach (var notice in new[] { true, false }) // 知らせのあとは、記録を開く画面
            {
                Assert.True(Until(() => Dialog(notice) != null), notice ? "知らせが出ない" : "続きが動かない");
                Wait(500); // 出たダイアログの見張り(DialogWatch)が文言を読み終えるまで
                ((WindowPattern)Dialog(notice)!.GetCurrentPattern(WindowPattern.Pattern)).Close();
            }
            Assert.True(Until(() => Shown() == null), "閉じない");
            app.CloseMainWindow();
            Assert.True(app.WaitForExit(5000), "閉じない");
            Assert.Equal(0, app.ExitCode);
        }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
    }

    [DesktopFact]
    public void 開始画面の保存で_編集画面で選んだ動画の形式を戻さない()
    {
        var path = Path.Combine(profile, @"AppData\Roaming\step_recorder\settings.json");
        var output = Path.Combine(profile, "records");
        Directory.CreateDirectory(output);
        MakeProfile(profile, new Settings { OutputDir = output, ClipFormat = ClipFormat.Gif, AutoUpdate = false, Fps = 30 });

        app = Open(AppExe, profile: profile);
        var main = app.MainWindowHandle;
        // 逃がせていなければ、利用者の設定を書く前にやめる
        Assert.Equal(output, ValueOf(main, "OutputDir"));

        // 起動したあとで、編集画面が形式を MP4 に変えて保存した
        var changed = Settings.Load(path);
        changed.ClipFormat = ClipFormat.Mp4;
        changed.Save(path);

        // フレームレートは保存した値で出て、選び直すと保存される
        var fps = Find(main, "Fps");
        Assert.Equal("30fps", ((SelectionPattern)fps.GetCurrentPattern(SelectionPattern.Pattern)).Current.GetSelection()[0].Current.Name);
        Choose(main, "Fps", "60fps");

        ((TogglePattern)Find(main, "CaptureCursor").GetCurrentPattern(TogglePattern.Pattern)).Toggle(); // 保存されたことの目印
        var open = (InvokePattern)Find(main, new PropertyCondition(AutomationElement.NameProperty, "記録を開く...")).GetCurrentPattern(InvokePattern.Pattern);
        _ = Task.Run(open.Invoke); // 設定を保存してからファイル選択を出す(出ている間は返らないことがある)

        Assert.True(Until(() => Settings.Load(path).CaptureCursor), "保存されない");
        Assert.Equal(ClipFormat.Mp4, Settings.Load(path).ClipFormat);
        Assert.Equal(60, Settings.Load(path).Fps);
    }
}
