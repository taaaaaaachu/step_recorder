using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using StepRecorder.Core;
using static StepRecorder.App.Tests.Desktop;

namespace StepRecorder.App.Tests;

/// <summary>Chrome の入力欄を実際に操作して、打った内容が正しい欄に残るかを確かめる。いつもの Chrome とは別のプロファイルで開く。</summary>
public sealed class BrowserE2ETests : IDisposable
{
    const ushort Tab = 0x09, Ctrl = 0x11, Space = 0x20;

    // 打つと先頭の候補が自動で選ばれる欄(aria-activedescendant)。data-delay は候補が出るまでの時間
    const string Page = """
        <!doctype html><meta charset="utf-8"><title>sr-browser-test</title>
        <style>body{font:20px sans-serif} input{font:inherit} [aria-selected=true]{background:#acf}</style>
        <p><input id="who" aria-label="氏名" autocomplete="off"> <input id="mail" aria-label="メール" autocomplete="off">
        <input id="pin" type="password" aria-label="暗証" autocomplete="off"> <input id="agree" type="checkbox" aria-label="同意">
        <p><input id="money" aria-label="金額" autocomplete="off" onblur="this.value = Number(this.value).toLocaleString()"> <input type="password" aria-label="暗証2" autocomplete="off">
        <p><input id="heavy" aria-label="照会" value="A001" autocomplete="off" onblur="const t = performance.now(); while (performance.now() - t < 1500);"> <input id="pin3" type="password" aria-label="暗証3" autocomplete="off">
        <input id="chat" aria-label="発言" autocomplete="off" onkeydown="if (event.key == 'Enter') this.value = ''">
        <button id="eye" onclick="pin3.type = 'text'; pin3.focus()">表示</button>
        <p><input class="city" id="city" aria-label="都市" data-delay="0"> <p><input class="city" id="slow" aria-label="駅" data-delay="400">
        <script>
        for (const box of document.querySelectorAll('.city')) {
          const list = document.createElement('ul'); list.id = box.id + 'List'; list.setAttribute('role', 'listbox'); box.after(list);
          Object.entries({ role: 'combobox', autocomplete: 'off', 'aria-autocomplete': 'list', 'aria-controls': list.id, 'aria-expanded': 'false' }).forEach(a => box.setAttribute(...a));
          const close = () => { list.innerHTML = ''; box.removeAttribute('aria-activedescendant'); box.setAttribute('aria-expanded', 'false'); };
          box.oninput = () => setTimeout(() => {
            list.innerHTML = '';
            [box.value + ' 1', box.value + ' 2'].forEach((t, i) => {
              const o = document.createElement('li'); o.id = box.id + i; o.textContent = t; o.setAttribute('role', 'option'); o.setAttribute('aria-selected', i == 0); list.append(o);
            });
            box.setAttribute('aria-expanded', 'true'); box.setAttribute('aria-activedescendant', box.id + '0');
          }, +box.dataset.delay);
          box.onblur = close;
        }
        </script>
        """;

    readonly string dir = Path.Combine(Path.GetTempPath(), "sr-browser-" + Guid.NewGuid());
    Process? chrome;

    public void Dispose()
    {
        try { chrome?.Kill(entireProcessTree: true); chrome?.WaitForExit(5000); } catch (InvalidOperationException) { }
        Until(() => { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); return true; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; } });
    }

    nint OpenPage()
    {
        Directory.CreateDirectory(dir);
        var page = Path.Combine(dir, "page.html");
        File.WriteAllText(page, Page);
        chrome = Launch(ChromeFactAttribute.Exe, $"--user-data-dir=\"{Path.Combine(dir, "profile")}\" --no-first-run --no-default-browser-check --disable-sync --force-renderer-accessibility --new-window \"{new Uri(page)}\"");
        Assert.True(Until(() => { chrome.Refresh(); return chrome.MainWindowTitle.StartsWith("sr-browser-test"); }, 15000), "ページが開かない");
        Find(chrome.MainWindowHandle, "city");
        return chrome.MainWindowHandle;
    }

    static void Keys(nint hwnd, string text)
    {
        foreach (var c in text) { PressKeys(hwnd, char.ToUpperInvariant(c)); Wait(60); }
    }

    static List<string> Inputs(Session s) =>
        [.. s.Steps.SelectMany(x => x.Operations).Where(o => o.Kind == OperationKind.TextInput).Select(o => $"{o.Element?.Name}={o.Text}")];

    RecorderEngine Record()
    {
        var engine = new RecorderEngine(new AppTarget(chrome!), Path.Combine(dir, "rec"), new Settings { DefaultMode = RecordMode.Manual });
        Directory.CreateDirectory(Path.Combine(dir, "rec"));
        engine.Start();
        engine.CaptureManual(); // 操作は直近のステップに足される
        Wait(800);
        return engine;
    }

    Session Stop(RecorderEngine engine)
    {
        var session = engine.Stop();
        var log = Path.Combine(dir, "rec", "error.log");
        Assert.False(File.Exists(log), File.Exists(log) ? File.ReadAllText(log) : "");
        return session;
    }

    [ChromeTheory]
    [InlineData("city", "都市")] // 候補がすぐ出る
    [InlineData("slow", "駅")] // 遅れて出る
    public void 候補が自動で選ばれる欄でも_打ち足しと打ち直しが残る(string id, string name)
    {
        var hwnd = OpenPage();
        ClickOn(hwnd, id);
        var engine = Record();
        Keys(hwnd, "tok");
        Wait(1000);
        Assert.Equal(ControlType.ListItem, AutomationElement.FocusedElement.Current.ControlType); // 候補の項目にフォーカスがあるように見える
        Wait(1500); // 手を止める
        Keys(hwnd, "yo");
        Wait(2500);
        PressKeys(hwnd, Ctrl, 'A');
        Wait(500);
        Keys(hwnd, "osaka");
        Wait(600);
        PressKeys(hwnd, Tab);
        Wait(1000);
        Assert.Equal("osaka", ValueOf(hwnd, id));
        var inputs = Inputs(Stop(engine));
        Assert.All(inputs, i => Assert.StartsWith(name + "=", i));
        Assert.Contains($"{name}=tokyo", inputs);
        Assert.Equal($"{name}=osaka", inputs[^1]);
    }

    [ChromeFact]
    public void Enterのあと値が残る欄で打ち直しても_時間がたてば文字が見える()
    {
        var hwnd = OpenPage();
        ClickOn(hwnd, "who");
        var engine = Record();
        engine.ToggleClip();
        Wait(1000);
        Keys(hwnd, "10");
        PressKeys(hwnd, 0x0D);
        Wait(500);
        PressKeys(hwnd, Ctrl, 'A');
        Keys(hwnd, "1");
        PressKeys(hwnd, Ctrl, 'C'); // 確かめている途中の、ほかのキー
        Wait(4500);
        engine.ToggleClip();
        Assert.Equal(["1", "0", "1"], Chars(Stop(engine)));
    }

    /// <summary>打ってすぐ Tab を押し、離れると書式も変わる。前の欄の値が変わっても、パスワードを伏せたままにする。</summary>
    [ChromeTheory]
    [InlineData(0)]
    [InlineData(15)]
    public void 前の欄の値が離れたあとに変わっても_パスワードは伏せたまま(int interval)
    {
        var hwnd = OpenPage();
        ClickOn(hwnd, "money");
        var engine = Record();
        engine.ToggleClip();
        Wait(1000);
        foreach (var vk in new ushort[] { '1', '2', '3', '4', Tab, '1', 'Y', 'Z' }) { PressKeys(hwnd, vk); Wait(interval); }
        Wait(2500);
        Assert.Equal("1,234", ValueOf(hwnd, "money"));
        engine.ToggleClip();
        var keys = Stop(engine).Steps.Single(s => s.VideoFile != null).Keys!.Where(k => k.IsChar).Select(k => k.Text.ToLowerInvariant()).ToList();
        Assert.Equal(["●", "●", "●"], keys[^3..]);
    }

    static List<string> Chars(Session s) => [.. s.Steps.Single(x => x.VideoFile != null).Keys!.Where(k => k.IsChar).Select(k => k.Text.ToLowerInvariant())];

    /// <summary>欄を離れるとページがしばらく固まり、その間に打ったパスワードがあとから入る。打っていない欄から、Tab とクリックで移る。</summary>
    [ChromeTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ページが固まっている間に打っても_パスワードは伏せたまま(bool tab)
    {
        var hwnd = OpenPage();
        ClickOn(hwnd, "heavy");
        Wait(500);
        var engine = Record();
        engine.ToggleClip();
        Wait(1000);
        if (tab) PressKeys(hwnd, Tab); else ClickOn(hwnd, "pin3");
        foreach (var c in "SECRET") { PressKeys(hwnd, c); Wait(200); }
        Wait(3500);
        engine.ToggleClip();
        var session = Stop(engine);
        Assert.Equal(Enumerable.Repeat("●", 6), Chars(session));
        Assert.DoesNotContain(Inputs(session), i => i.StartsWith("照会"));
    }

    [ChromeFact]
    public void Enterで送る欄に続けて打っても_文字が見える()
    {
        var hwnd = OpenPage();
        ClickOn(hwnd, "chat");
        var engine = Record();
        engine.ToggleClip();
        Wait(1000);
        Keys(hwnd, "abc");
        PressKeys(hwnd, 0x0D);
        Wait(300);
        Keys(hwnd, "def");
        PressKeys(hwnd, 0x0D);
        Wait(500);
        Keys(hwnd, "5");
        PressKeys(hwnd, 0x0D);
        Wait(500);
        Keys(hwnd, "78");
        PressKeys(hwnd, 0x0D);
        Wait(1500);
        engine.ToggleClip();
        var session = Stop(engine);
        Assert.Equal(["a", "b", "c", "d", "e", "f", "5", "7", "8"], Chars(session));
        Assert.DoesNotContain("発言=", Inputs(session));
        Assert.Contains("発言=abc", Inputs(session));
    }

    [ChromeFact]
    public void ページの余白を押してから打ったキーも_時間がたてば見える()
    {
        var hwnd = OpenPage();
        var engine = Record();
        engine.ToggleClip();
        Wait(1000);
        var page = AutomationElement.FromHandle(hwnd).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)).Current.BoundingRectangle;
        Click(hwnd, (int)page.Right - 60, (int)page.Bottom - 60);
        Wait(300);
        Keys(hwnd, "j");
        Wait(5500);
        engine.ToggleClip();
        Assert.Equal(["j"], Chars(Stop(engine)));
    }

    [ChromeFact]
    public void パスワードを表示してから直しても_伏せたまま()
    {
        var hwnd = OpenPage();
        ClickOn(hwnd, "pin3");
        var engine = Record();
        engine.ToggleClip();
        Wait(1000);
        Keys(hwnd, "ab");
        ClickOn(hwnd, "eye");
        Wait(500);
        Keys(hwnd, "c");
        Wait(2500);
        Assert.Equal("abc", ValueOf(hwnd, "pin3"), ignoreCase: true);
        engine.ToggleClip();
        var session = Stop(engine);
        Assert.Equal(["●", "●", "●"], Chars(session));
        Assert.All(Inputs(session), i => Assert.Equal("暗証3=●●●●", i));
    }

    [ChromeFact]
    public void ページの本体で打っても_入力として残らない()
    {
        var hwnd = OpenPage();
        var engine = Record();
        Keys(hwnd, " a");
        Wait(2000);
        Assert.Empty(Inputs(Stop(engine)));
    }

    [ChromeFact]
    public void 欄を飛ばしてチェックボックスを押しても_打った欄だけが残る()
    {
        var hwnd = OpenPage();
        ClickOn(hwnd, "who");
        var engine = Record();
        Keys(hwnd, "ab");
        PressKeys(hwnd, Tab); // メール
        PressKeys(hwnd, Tab); // 暗証
        PressKeys(hwnd, Tab); // 同意
        Wait(300);
        PressKeys(hwnd, Space);
        Wait(2000);
        Assert.Equal(["氏名=ab"], Inputs(Stop(engine)));
    }

    [ChromeFact]
    public void チェックボックスの上のSpaceは_キー操作として残り_伏せられない()
    {
        var hwnd = OpenPage();
        ClickOn(hwnd, "who");
        var engine = Record();
        engine.ToggleClip();
        Wait(1000);
        for (var i = 0; i < 3; i++) { PressKeys(hwnd, Tab); Wait(100); }
        Wait(300);
        PressKeys(hwnd, Space);
        Wait(200);
        PressKeys(hwnd, Tab);
        Wait(500);
        engine.ToggleClip();
        var session = Stop(engine);
        Assert.Contains("Space", session.Steps.SelectMany(s => s.Operations).Select(o => o.Keys));
        var key = Assert.Single(session.Steps.Single(s => s.VideoFile != null).Keys!, k => k.IsChar);
        Assert.NotEqual("●", key.Text);
    }

    [ChromeTheory]
    [InlineData(60)] // 速い人の打鍵
    [InlineData(0)] // 自動入力など。Chrome のフォーカスの移動が追いつかない
    public void 録画中に続けて打っても_パスワードだけが伏せられる(int interval)
    {
        var hwnd = OpenPage();
        ClickOn(hwnd, "mail");
        var engine = Record();
        engine.ToggleClip();
        Wait(1000);
        Keys(hwnd, "ab");
        Wait(300);
        foreach (var vk in new ushort[] { Tab, 'X', 'Y', Tab }) { PressKeys(hwnd, vk); Wait(interval); }
        Wait(1500);
        engine.ToggleClip();
        var session = Stop(engine);
        var keys = session.Steps.Single(s => s.VideoFile != null).Keys!.Where(k => k.IsChar).Select(k => k.Text.ToLowerInvariant()).ToList();
        Assert.Equal(["a", "b", "●", "●"], keys);
        Assert.Equal(interval == 0 ? ["メール=ab"] : ["メール=ab", "暗証=●●●●"], Inputs(session)); // 間が無いと、暗証の欄を一度も見られない
    }
}

/// <summary>Chrome が入っていて、STEP_RECORDER_E2E=1 のときだけ走る。</summary>
public sealed class ChromeFactAttribute : FactAttribute
{
    public static readonly string Exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe");
    public static string? SkipReason => !InputAllowed ? "STEP_RECORDER_E2E=1 で有効になる(実行中はマウスとキーボードが動く)" : !File.Exists(Exe) ? "Chrome が入っていない" : null;
    public ChromeFactAttribute() => Skip = SkipReason;
}

public sealed class ChromeTheoryAttribute : TheoryAttribute
{
    public ChromeTheoryAttribute() => Skip = ChromeFactAttribute.SkipReason;
}
