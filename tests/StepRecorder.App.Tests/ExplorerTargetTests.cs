using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using static StepRecorder.App.Tests.Desktop;

namespace StepRecorder.App.Tests;

/// <summary>Explorer。タスクバーなどと同じプロセスなので、フォルダーのウィンドウだけを相手にする。入力は送らない。</summary>
public sealed class ExplorerTargetTests : IDisposable
{
    readonly string dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sr-explorer-" + Guid.NewGuid())).FullName;
    nint folder;

    public void Dispose()
    {
        if (folder != 0)
        {
            PostMessage(folder, 0x10 /*WM_CLOSE*/, 0, 0);
            Until(() => !IsWindow(folder));
        }
        try { Directory.Delete(dir, true); } catch (IOException) { } // Explorer がまだつかんでいる
    }

    static List<nint> Folders()
    {
        var found = new List<nint>();
        for (var h = Native.GetTopWindow(0); h != 0; h = Native.GetWindow(h, Native.GW_HWNDNEXT))
            if (Native.ClassName(h) == "CabinetWClass" && Native.IsWindowVisible(h)) found.Add(h);
        return found;
    }

    /// <summary>このテストのフォルダーを開いた、新しいウィンドウだけを使う(利用者のフォルダーには触らない)。</summary>
    void OpenFolder()
    {
        var before = Folders();
        using (Process.Start("explorer.exe", $"/n,\"{dir}\"")) { }
        Assert.True(Until(() => (folder = Folders().Except(before).FirstOrDefault(h => Native.Text(h).Contains(Path.GetFileName(dir)))) != 0 && AppProcesses.IsListable(folder), 10000), "フォルダーが開かない");
    }

    [DesktopFact]
    public void フォルダーを開いていれば一覧に出て_タスクバーとデスクトップは相手にしない()
    {
        OpenFolder();
        var pid = Native.ProcessId(folder);
        var listed = AppProcesses.ListedWindows();
        Assert.Equal("CabinetWClass", Native.ClassName(listed[pid]));

        var target = new AppTarget(Process.GetProcessById((int)pid), folder);
        Assert.True(target.IsAvailable);
        Assert.Equal(folder, target.InitialWindow);
        Assert.True(target.OwnsClick(folder, default));
        Assert.True(target.OwnsKey(folder));
        foreach (var name in new[] { "Shell_TrayWnd", "Progman" })
        {
            var shell = Native.FindWindow(name, null);
            Assert.NotEqual(0, shell);
            Assert.False(target.OwnsClick(shell, default), name);
            Assert.False(target.OwnsKey(shell), name);
            Assert.False(AppProcesses.IsListable(shell), name);
        }
        // タスクバーとデスクトップが持つ、ツールチップなどの隠れた窓も相手にしない
        foreach (var thread in new[] { "Shell_TrayWnd", "Progman" }.Select(name => Native.GetWindowThreadProcessId(Native.FindWindow(name, null), out _)))
        {
            var parts = new List<nint>();
            EnumThreadWindows(thread, (h, _) => { if (Native.ClassName(h) == "tooltips_class32") parts.Add(h); return true; }, 0);
            Assert.NotEmpty(parts);
            Assert.All(parts, h => Assert.False(target.OwnsClick(h, default)));
        }
        var captured = WindowCapture.AppWindows(folder, new AppProcesses(pid)).Select(w => Native.ClassName(w.Hwnd)).ToList();
        Assert.Contains("CabinetWClass", captured);
        Assert.DoesNotContain("Shell_TrayWnd", captured);
        Assert.DoesNotContain("Progman", captured);
        Assert.NotEqual("", target.CollectEvidence().Screen);
    }

    [DesktopFact]
    public void 録画には音を入れない()
    {
        OpenFolder();
        var target = new AppTarget(Process.GetProcessById((int)Native.ProcessId(folder)), folder);
        var path = Path.Combine(Path.GetTempPath(), Path.GetFileName(dir) + ".mp4");
        try
        {
            var rec = target.StartVideo(folder, path, false, () => false, StepRecorder.Core.FrameRate.Default);
            Wait(1000);
            rec.Stop();
            Assert.Null(rec.AudioFailure); // 失敗ではない
            Assert.True(rec.HasVideo);
            Assert.False(VideoClips.HasAudio(path));
        }
        finally { File.Delete(path); }
    }

    [DesktopFact]
    public void 開始画面の一覧からフォルダーを選べる()
    {
        OpenFolder();
        var app = Open(AppExe);
        try { Choose(Find(app.MainWindowHandle, "Targets"), name => name.StartsWith("explorer — ", StringComparison.OrdinalIgnoreCase)); }
        finally { Close(app); }
    }

    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint thread, Native.EnumWindowsProc proc, nint l);
    [DllImport("user32.dll")] static extern bool PostMessage(nint hwnd, uint msg, nint w, nint l);
    [DllImport("user32.dll")] static extern bool IsWindow(nint hwnd);
}
