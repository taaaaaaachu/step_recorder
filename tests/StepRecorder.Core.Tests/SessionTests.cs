using System.Text.Json;

namespace StepRecorder.Core.Tests;

public class SessionTests
{
    [Fact]
    public void ステップが無くても全編の動画があれば残す()
    {
        Assert.False(new Session().HasContent);
        Assert.True(new Session { Videos = [new() { File = "video.mp4" }] }.HasContent);
        Assert.True(new Session { Steps = [new()] }.HasContent);
        Assert.DoesNotContain("hasContent", JsonSerializer.Serialize(new Session(), SessionStore.Options));
    }

    [Fact]
    public void バージョン1の記録は全編の動画を_Videosに移して読む()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sr-test-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, SessionStore.FileName), """
                {
                  "version": 1,
                  "steps": [ { "id": 1, "videoTime": "00:00:02" }, { "id": 2 } ],
                  "videoFile": "video.mp4",
                  "keys": [ { "time": "00:00:01", "text": "a", "isChar": true } ],
                  "mouse": [ { "time": "00:00:01.5", "x": 3, "y": 4, "action": "left" } ]
                }
                """);
            var s = SessionStore.Load(dir);
            var v = Assert.Single(s.Videos);
            Assert.Equal(("video.mp4", "a", 3), (v.File, v.Keys![0].Text, v.Mouse![0].X));
            Assert.Equal(["video.mp4", null], s.Steps.Select(st => st.TimelineVideo));

            // 保存し直すと新しい形式だけになる
            SessionStore.Save(s, dir);
            var json = File.ReadAllText(Path.Combine(dir, SessionStore.FileName));
            Assert.DoesNotContain("\"videoFile\"", json);
            Assert.Contains("\"version\": 2", json);
            Assert.Equal("video.mp4", Assert.Single(SessionStore.Load(dir).Videos).File);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void 続けて記録する全編の動画は_使っていない名前にする()
    {
        var rec = new Recording(new Session());
        Assert.Equal("video.mp4", rec.NextFullVideoFile);
        rec.Session.Videos.Add(new() { File = "video.mp4" });
        Assert.Equal("video-2.mp4", rec.NextFullVideoFile);
        rec.Session.Videos.Add(new() { File = "video-2.mp4" });
        Assert.Equal("video-3.mp4", rec.NextFullVideoFile);
        rec.Session.Steps.Add(new() { VideoTime = TimeSpan.Zero, TimelineVideo = "video-3.mp4" }); // 録っている途中で落ちて、動画は載らなかった
        Assert.Equal("video-4.mp4", rec.NextFullVideoFile);
    }

    [Theory]
    [InlineData("images/0001.png", true)]
    [InlineData("images/../video.mp4", true)]
    [InlineData("../other/0001.png", false)]
    [InlineData("images/../../x.png", false)]
    [InlineData(@"C:\Windows\win.ini", false)]
    [InlineData(@"\\server\share\x.png", false)]
    [InlineData("//server/share/x.png", false)]
    [InlineData("images/a.png:stream", false)]
    public void 記録フォルダの外を指す記録は開かない(string file, bool ok)
    {
        var dir = Path.Combine(Path.GetTempPath(), "sr-test-" + Guid.NewGuid());
        try
        {
            foreach (var s in new Session[] { new() { Steps = [new() { ImageFile = file }] }, new() { Steps = [new() { VideoFile = file }] }, new() { Videos = [new() { File = file }] } })
            {
                SessionStore.Save(s, dir);
                if (ok) SessionStore.Load(dir);
                else Assert.Throws<InvalidDataException>(() => SessionStore.Load(dir));
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ドライブ直下の記録も開ける()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        Assert.True(SessionStore.IsInside(root, "images/0001.png"));
        Assert.True(SessionStore.IsInside(Path.GetTempPath(), "images/0001.png")); // 末尾に区切りのあるフォルダ
    }

    [Fact]
    public void 編集欄を使い回す表では_別のセルへの入力をまとめない()
    {
        var rec = new Recording(new Session());
        rec.AddStep(CaptureTrigger.Manual, new("画面", "W", "Demo"), "images/0001.png", 100, 100, DateTimeOffset.Now);
        foreach (var (text, cell) in new[] { ("1", true), ("10", false), ("20", true) })
            rec.AddOperation(new() { Kind = OperationKind.TextInput, Text = text, NewCell = cell, Element = new("数量", "Edit", "", null) { RuntimeId = "2.1" } });
        Assert.Equal(["10", "20"], rec.Session.Steps[0].Operations.Select(o => o.Text));
        Assert.DoesNotContain("ewCell", JsonSerializer.Serialize(rec.Session, SessionStore.Options));
    }

    [Fact]
    public void 名前の無い別々の欄への入力は_1つにまとめない()
    {
        var rec = new Recording(new Session());
        rec.AddStep(CaptureTrigger.Manual, new("画面", "W", "Demo"), "images/0001.png", 100, 100, DateTimeOffset.Now);
        void Type(string id, string text) => rec.AddOperation(new() { Kind = OperationKind.TextInput, Text = text, Element = new("", "Edit", "", null) { RuntimeId = id } });
        Type("1.1", "a");
        Type("1.1", "ab");
        Type("1.2", "c");
        Type("", "d"); // 識別子が取れなければ、同じ欄とは言えない
        Type("", "e");
        // 表の各行のように、名前が同じでも別の欄
        rec.AddOperation(new() { Kind = OperationKind.TextInput, Text = "10", Element = new("数量", "Edit", "", null) { RuntimeId = "2.1" } });
        rec.AddOperation(new() { Kind = OperationKind.TextInput, Text = "20", Element = new("数量", "Edit", "", null) { RuntimeId = "2.2" } });
        Assert.Equal(["ab", "c", "d", "e", "10", "20"], rec.Session.Steps[0].Operations.Select(o => o.Text));
        Assert.DoesNotContain("untimeId", JsonSerializer.Serialize(rec.Session, SessionStore.Options));
    }

    [Fact]
    public void 全編から切り出した区間は_その全編のキーとマウスを使う()
    {
        var s = new Session
        {
            Videos =
            [
                new() { File = "video.mp4", Keys = [new(TimeSpan.FromSeconds(1), "A", true)], Mouse = [new(TimeSpan.FromSeconds(1), 1, 1, MouseAction.Left)] },
                new() { File = "video-2.mp4", Keys = [new(TimeSpan.FromSeconds(1), "B", true)], Mouse = [new(TimeSpan.FromSeconds(1), 2, 2, MouseAction.Right)] },
            ],
        };
        var second = new Step { VideoFile = "video-2.mp4" };
        Assert.Equal(["B"], KeyOverlay.Recorded(s, second).Select(k => k.Text));
        Assert.Equal([2], MouseOverlay.Recorded(s, second).Select(m => m.X));
        Assert.Equal(["A"], KeyOverlay.Recorded(s, new Step { VideoFile = "video.mp4" }).Select(k => k.Text));
        // 録画ボタンの動画は、そのステップのもの
        Assert.Equal(["C"], KeyOverlay.Recorded(s, new Step { VideoFile = "videos/0003.mp4", Keys = [new(TimeSpan.FromSeconds(1), "C", true)] }).Select(k => k.Text));
    }

    [Fact]
    public void 対象の名前は読み書きでき_表題に出る()
    {
        var s = new Session { TargetName = "画面2", CreatedAt = new DateTimeOffset(2026, 11, 23, 10, 15, 0, TimeSpan.Zero) };
        Assert.Contains("\"targetName\"", JsonSerializer.Serialize(s, SessionStore.Options));
        Assert.Equal("画面2 操作記録 (2026-11-23)", Export.Title(SessionStore.Clone(s)));
        Assert.Equal("20261123-101500_画面2", Settings.SessionFolderName(s.CreatedAt, s.TargetName));
    }
}
