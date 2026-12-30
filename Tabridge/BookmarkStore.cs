using System.Text.Json;

namespace Tabridge;

/// <summary>ブックマークした動画1本。</summary>
public sealed class Bookmark
{
    public string Path { get; set; } = "";
    /// <summary>最後に見ていた位置（秒）。0 なら最初から。</summary>
    public double Position { get; set; }
    public double Duration { get; set; }
    public DateTime Added { get; set; } = DateTime.Now;
    public DateTime LastPlayed { get; set; } = DateTime.Now;
    /// <summary>ファイル ID（外で移動されても追いかける。NTFS／ReFS 以外は null）。</summary>
    public string? FileId { get; set; }
}

/// <summary>動画のブックマーク（と再生位置）の保存。<c>%APPDATA%\Tabridge\bookmarks.json</c>（テストモードでは設定ファイルの隣）。
/// 一覧の読み込みはスレッドプールで行うため、全操作を lock で守る。</summary>
public static class BookmarkStore
{
    private static readonly object Gate = new();
    private static List<Bookmark>? _items;
    private static bool _dirty;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string FilePath => AppSettings.SiblingPath("bookmarks.json");

    private static List<Bookmark> Items
    {
        get
        {
            if (_items is not null) return _items;
            try { _items = JsonSerializer.Deserialize<List<Bookmark>>(File.ReadAllText(FilePath), Json) ?? new(); }
            catch { _items = new(); }
            return _items;
        }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public static bool Contains(string path) { lock (Gate) return Items.Any(b => Same(b.Path, path)); }

    public static Bookmark? Get(string path) { lock (Gate) return Items.FirstOrDefault(b => Same(b.Path, path)); }

    public static List<Bookmark> Snapshot() { lock (Gate) return Items.Select(Copy).ToList(); }

    private static Bookmark Copy(Bookmark b) => new() { Path = b.Path, Position = b.Position, Duration = b.Duration, Added = b.Added, LastPlayed = b.LastPlayed, FileId = b.FileId };

    /// <summary>追加／削除を切り替える。追加したら true。</summary>
    public static bool Toggle(string path, double position = 0, double duration = 0)
    {
        lock (Gate)
        {
            var existing = Items.FirstOrDefault(b => Same(b.Path, path));
            if (existing is not null) { Items.Remove(existing); Save(); return false; }
            Items.Add(new Bookmark { Path = path, Position = position, Duration = duration, FileId = FileIdentity.Get(path) });
            Save();
            return true;
        }
    }

    public static bool Remove(string path)
    {
        lock (Gate)
        {
            var n = Items.RemoveAll(b => Same(b.Path, path));
            if (n > 0) Save();
            return n > 0;
        }
    }

    /// <summary>再生位置を覚える（ブックマーク済みのときだけ）。ディスクへの書き込みは <see cref="Flush"/> でまとめて。</summary>
    public static void SetPosition(string path, double position, double duration)
    {
        lock (Gate)
        {
            if (Items.FirstOrDefault(b => Same(b.Path, path)) is not { } b) return;
            b.Position = position;
            if (duration > 0) b.Duration = duration;
            b.LastPlayed = DateTime.Now;
            _dirty = true;
        }
    }

    /// <summary>移動・名前変更に追従する。フォルダーごとの移動なら、その下のブックマークも付け替える。</summary>
    public static int Moved(string from, string to)
    {
        var n = 0;
        lock (Gate)
        {
            var prefix = from.TrimEnd('\\', '/') + "\\";
            foreach (var b in Items)
            {
                if (Same(b.Path, from)) { b.Path = to; b.FileId = FileIdentity.Get(to) ?? b.FileId; n++; }
                else if (b.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    b.Path = to.TrimEnd('\\', '/') + "\\" + b.Path[prefix.Length..];
                    b.FileId = FileIdentity.Get(b.Path) ?? b.FileId; // 別のドライブへ移すと ID は変わる
                    n++;
                }
            }
            if (n > 0) Save();
        }
        return n;
    }

    /// <summary>見つからなくなったブックマークを外す。ドライブごと無い（接続されていない）ものは残す。外した件数を返す。</summary>
    public static int PruneMissing() => PruneMissing(out _);

    /// <summary>
    /// 見つからないブックマークは、ファイル ID で移動先を探して付け替え（found 件）、探せないものだけ外す（戻り値の件数）。
    /// ID をまだ覚えていないブックマーク（以前の版で登録したもの）は、ファイルがあるうちに覚える。
    /// </summary>
    public static int PruneMissing(out int found)
    {
        lock (Gate)
        {
            var removed = 0;
            var changed = false;
            found = 0;
            foreach (var b in Items.ToList())
            {
                if (File.Exists(b.Path))
                {
                    if (FileIdentity.Get(b.Path) is { } id && id != b.FileId) { b.FileId = id; changed = true; }
                    continue;
                }
                if (!DriveIsPresent(b.Path)) continue;
                if (b.FileId is { } known && FileIdentity.Find(b.Path, known) is { } moved)
                {
                    if (Items.Any(o => o != b && Same(o.Path, moved))) { Items.Remove(b); changed = true; continue; } // 移動先が登録済み
                    b.Path = moved;
                    found++;
                }
                else
                {
                    Items.Remove(b);
                    removed++;
                }
            }
            if (changed || found > 0 || removed > 0) Save();
            return removed;
        }
    }

    /// <summary>
    /// path がまだブックマークに無いとき、外で移動・名前変更されたブックマーク済みのファイルなら付け替える（付け替えたら true）。
    /// </summary>
    public static bool Relink(string path)
    {
        lock (Gate)
        {
            if (Items.Any(b => Same(b.Path, path)) || FileIdentity.Get(path) is not { } id) return false;
            var drive = System.IO.Path.GetPathRoot(path) ?? "";
            // ID はドライブごとの番号なので、同じドライブにあった、今は無いものだけ
            var moved = Items.FirstOrDefault(b => b.FileId == id && b.Path.StartsWith(drive, StringComparison.OrdinalIgnoreCase) && !File.Exists(b.Path));
            if (moved is null) return false;
            moved.Path = path;
            Save();
            return true;
        }
    }

    /// <summary>ブックマークのファイルが、いま無いだけ（外付けやネットワークが切れている）か。</summary>
    public static bool DriveIsPresent(string path)
    {
        try
        {
            var root = System.IO.Path.GetPathRoot(path);
            return !string.IsNullOrEmpty(root) && Directory.Exists(root);
        }
        catch { return false; }
    }

    public static void Flush() { lock (Gate) if (_dirty) Save(); }

    /// <summary>メモリ上の内容を捨てる（テスト用。次に読むときファイルから読み直す）。</summary>
    public static void Reset() { lock (Gate) { _items = null; _dirty = false; } }

    private static void Save()
    {
        _dirty = false;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Items, Json));
        }
        catch { /* 保存できなくても動作は続ける */ }
    }
}
