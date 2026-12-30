using System.Security.Principal;
using System.Text;

namespace Tabridge;

/// <summary>
/// ごみ箱の中身を直接読んで、削除したものを元の場所へ戻す。
/// ごみ箱は各ドライブの「$Recycle.Bin\(ユーザーのSID)」にあり、1項目につき「$I…」（元のパスと削除日時）と
/// 「$R…」（本体）のペアで置かれる。シェルの COM を使わないので、表示言語や「拡張子を隠す」設定に左右されない。
/// 対象はローカルのドライブだけ（ネットワークドライブの削除はごみ箱に入らない）。
/// </summary>
public static class RecycleBin
{
    public sealed record Item(string InfoPath, string DataPath, string Original, DateTime DeletedUtc);

    /// <summary>そのドライブの、現在のユーザーのごみ箱フォルダー。なければ null。</summary>
    private static string? BinFolderOf(string path)
    {
        try
        {
            var sid = WindowsIdentity.GetCurrent().User?.Value;
            var root = Path.GetPathRoot(path);
            if (sid is null || string.IsNullOrEmpty(root)) return null;
            var dir = Path.Combine(root, "$Recycle.Bin", sid);
            return Directory.Exists(dir) ? dir : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>「$I」ファイルを読む。形式: 版(8) サイズ(8) 削除日時(8) [版2: 文字数(4)] 元のパス(UTF-16)。</summary>
    private static Item? Parse(string infoPath)
    {
        try
        {
            var b = File.ReadAllBytes(infoPath);
            if (b.Length < 28) return null;
            var version = BitConverter.ToInt64(b, 0);
            var deleted = DateTime.FromFileTimeUtc(BitConverter.ToInt64(b, 16));
            string original;
            if (version == 2)
            {
                var chars = BitConverter.ToInt32(b, 24);
                if (chars <= 0 || 28 + (chars * 2) > b.Length) return null;
                original = Encoding.Unicode.GetString(b, 28, chars * 2);
            }
            else
            {
                original = Encoding.Unicode.GetString(b, 24, Math.Min(520, b.Length - 24));
            }
            original = original.TrimEnd('\0');

            var name = Path.GetFileName(infoPath);
            var data = Path.Combine(Path.GetDirectoryName(infoPath)!, "$R" + name[2..]);
            return new Item(infoPath, data, original, deleted);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>元のパスが一致する項目のうち、一番新しいもの。<paramref name="notBeforeUtc"/> より前に削除されたものは無視する。</summary>
    public static Item? Find(string originalPath, DateTime? notBeforeUtc = null)
    {
        var bin = BinFolderOf(originalPath);
        if (bin is null) return null;
        var target = originalPath.TrimEnd('\\', '/');

        Item? best = null;
        foreach (var info in Directory.EnumerateFiles(bin, "$I*"))
        {
            if (Parse(info) is not { } item) continue;
            if (!string.Equals(item.Original.TrimEnd('\\', '/'), target, StringComparison.OrdinalIgnoreCase)) continue;
            if (notBeforeUtc is { } limit && item.DeletedUtc < limit) continue;
            if (!File.Exists(item.DataPath) && !Directory.Exists(item.DataPath)) continue;
            if (best is null || item.DeletedUtc > best.DeletedUtc) best = item;
        }
        return best;
    }

    /// <summary>ごみ箱の中の、そのパスの一番新しい項目を元の場所へ戻す。成功なら null、失敗なら理由。</summary>
    public static string? Restore(string originalPath)
    {
        var name = Path.GetFileName(originalPath.TrimEnd('\\', '/'));
        if (Find(originalPath) is not { } item) return $"ごみ箱に「{name}」が見つかりません";
        if (File.Exists(originalPath) || Directory.Exists(originalPath))
            return $"元の場所に同じ名前がすでにあります: {name}";
        try
        {
            var parent = Path.GetDirectoryName(originalPath.TrimEnd('\\', '/'));
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            if (Directory.Exists(item.DataPath)) Directory.Move(item.DataPath, originalPath);
            else File.Move(item.DataPath, originalPath);
            File.Delete(item.InfoPath); // 一覧から消す（$R を戻しただけだと「壊れた項目」が残る）
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"「{name}」を元に戻せません: {ex.Message}";
        }
    }
}
