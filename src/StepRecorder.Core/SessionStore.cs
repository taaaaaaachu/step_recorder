using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace StepRecorder.Core;

/// <summary>session.json の読み書き。</summary>
public static class SessionStore
{
    public const string FileName = "session.json";

    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        // 日本語をエスケープせずに書き、手で読める JSON にする
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    public static void Save(Session session, string dir)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, FileName);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(session, Options));
        File.Move(tmp, path, overwrite: true); // 書きかけで壊さない
    }

    public static Session Load(string dir)
    {
        var s = JsonSerializer.Deserialize<Session>(File.ReadAllText(Path.Combine(dir, FileName)), Options)
            ?? throw new InvalidDataException($"{FileName} が空です");
        s.Upgrade();
        var files = s.Steps.SelectMany(st => new[] { st.ImageFile, st.VideoFile }).Concat(s.Videos.Select(v => v.File));
        if (files.FirstOrDefault(f => !string.IsNullOrEmpty(f) && !IsInside(dir, f)) is { } outside)
            throw new InvalidDataException($"記録フォルダの外のファイルを指しています: {outside}");
        return s;
    }

    /// <summary>file(session.json に書かれた相対パス)が dir の中を指すか。手を加えた session.json で、外のファイルを読み書き・削除させない。</summary>
    public static bool IsInside(string dir, string file)
    {
        if (Path.IsPathRooted(file) || file.Contains(':') || file.Contains('\0')) return false;
        var root = Path.GetFullPath(dir);
        if (!Path.EndsInDirectorySeparator(root)) root += Path.DirectorySeparatorChar; // ドライブ直下は初めから付いている
        return Path.GetFullPath(Path.Combine(root, file)).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>セッションの深い写し。</summary>
    public static Session Clone(Session s) =>
        JsonSerializer.Deserialize<Session>(JsonSerializer.Serialize(s, Options), Options)!;
}
