using System.Diagnostics;
using System.Windows;
using Velopack;
using Velopack.Sources;

namespace StepRecorder.App;

/// <summary>GitHub Releases からの自動更新。</summary>
static class Updater
{
    public const string Repo ="https://github.com/taaaaaaachu/step_recorder";

    static readonly UpdateManager Manager = new(new GithubSource(Repo, null, false));

    const string OthersText = "step_recorder がほかにも開いているので、更新できません。すべて閉じてから、もう一度「今すぐ確認」を押してください。";

    /// <summary>step_recorder がほかにも起動しているか。更新を適用すると、そちらも記録中や編集中でも強制的に終わる。</summary>
    static bool OthersRunning()
    {
        using var me = Process.GetCurrentProcess();
        var all = Process.GetProcessesByName(me.ProcessName);
        foreach (var p in all) p.Dispose();
        return all.Length > 1;
    }

    /// <summary>
    /// 更新があれば確認してから適用・再起動する。
    /// 起動時の確認(manual=false)では、更新がないときも通信に失敗したときも何も言わない(次回の起動で再確認)。
    /// 手動の確認では、その結果も知らせる。
    /// </summary>
    public static async Task CheckAsync(Window owner, bool manual = false)
    {
        void Tell(string text) { if (manual) MessageBox.Show(owner, text, "step_recorder"); }
        if (!Manager.IsInstalled) { Tell("インストールされていないため、更新を確認できません。"); return; } // dotnet run など
        try
        {
            var info = await Manager.CheckForUpdatesAsync();
            if (!owner.IsVisible) return; // 待つ間に記録や編集を始めていたら、じゃまをしない
            if (info == null) { Tell($"最新のバージョン({AppVersion.Current})です。"); return; }
            if (OthersRunning()) { Tell(OthersText); return; }
            var ok = MessageBox.Show(owner, $"新しいバージョン {info.TargetFullRelease.Version} があります。更新して再起動しますか?",
                "step_recorder", MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (ok != MessageBoxResult.Yes || !owner.IsVisible) return; // 答える間に編集画面が開いていたら、適用しない
            manual = true; // 更新すると答えたあとの失敗は、起動時の確認でも知らせる
            // 適用するとアプリが終わるので、それまで記録や編集を始めさせない
            var progress = new ProgressWindow("更新しています", "新しいバージョンをダウンロードしています...", owner);
            progress.ShowWhile(() => Manager.DownloadUpdatesAsync(info, p => progress.Report("新しいバージョンをダウンロードしています...", p / 100.0)));
            if (OthersRunning()) { Tell(OthersText); return; }
            Manager.ApplyUpdatesAndRestart(info);
        }
        catch (Exception e) { Tell($"更新できませんでした。\n{e.Message}"); }
    }
}
