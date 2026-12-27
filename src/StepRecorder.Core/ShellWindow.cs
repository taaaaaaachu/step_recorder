namespace StepRecorder.Core;

/// <summary>explorer.exe が受け持つ、フォルダーではないウィンドウ(タスクバー・デスクトップなど)。Explorer を記録するときは相手にしない。</summary>
public static class ShellWindow
{
    // ponytail: クラス名の一覧で見分ける。漏れたものは Explorer の操作として記録されるので、見つかったら足す
    static readonly HashSet<string> Classes = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", // デスクトップ
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "TaskListThumbnailWnd", // タスクバー
        "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland", // 隠れたアイコンの一覧
        "XamlExplorerHostIslandWindow", "XamlExplorerHostIslandWindow_WASDK", "MultitaskingViewFrame", "ForegroundStaging", // タスクビュー・Alt+Tab
        "Shell_InputSwitchTopLevelWindow", "Shell_InputSwitchDismissOverlay", "LauncherTipWnd", // 入力の切り替え・Win+X
    };

    public static bool IsHost(string exePath) => Path.GetFileName(exePath).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);

    public static bool Is(string className) => Classes.Contains(className);

    /// <summary>フォルダーのウィンドウか。</summary>
    public static bool IsFolder(string className) => className == "CabinetWClass";
}
