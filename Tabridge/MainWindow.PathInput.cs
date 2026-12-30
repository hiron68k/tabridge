namespace Tabridge;

// 入力されたパスの整形と、開けないフォルダーの判定（アドレス欄・Navigate 共通）。
public sealed partial class MainWindow
{
    /// <summary>
    /// 入力されたパスを整える: 前後の空白・引用符を外す、%VAR% を展開、/ を \ に、.. を解決、末尾の \ を外す（ルートは残す）。
    /// 使えない文字などで解釈できなければ null。
    /// </summary>
    internal static string? CleanPath(string text)
    {
        text = text.Trim().Trim('"').Trim();
        if (text.Length == 0) return "";
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(text.Replace('/', '\\'));
            if (expanded.Length == 2 && expanded[1] == ':') expanded += '\\';   // 「c:」はそのドライブのルート（カレントディレクトリに左右させない）
            var full = Path.GetFullPath(expanded);
            var root = Path.GetPathRoot(full) ?? "";
            if (full.Length > root.Length) full = full.TrimEnd('\\');
            return full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>実際の大文字小文字に直す（c:\windows → C:\Windows）。確かめられない部分はそのまま。</summary>
    internal static string FixCase(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return path;
            var current = char.ToUpperInvariant(root[0]) + root[1..];
            foreach (var part in path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                var found = Directory.EnumerateFileSystemEntries(current, part).FirstOrDefault();
                current = found is null ? Path.Combine(current, part) : found;
            }
            return current;
        }
        catch (Exception)
        {
            return path;
        }
    }

    /// <summary>フォルダーを開けるか確かめる。開けなければ日本語の理由を返す（Navigate の手前で使い、移動せずにステータスバーへ出す）。</summary>
    private static string? CheckFolderAccess(string path)
    {
        try
        {
            using var e = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
            e.MoveNext();
            return null;
        }
        catch (Exception ex)
        {
            return DescribeOpenError(ex, path);
        }
    }

    /// <summary>開けなかった理由を日本語の文にする（.NET の例外メッセージは英語のため）。</summary>
    internal static string DescribeOpenError(Exception ex, string path) => ex switch
    {
        UnauthorizedAccessException => $"アクセスが拒否されました: {path}",
        DirectoryNotFoundException => $"フォルダーが見つかりません: {path}",
        PathTooLongException => $"パスが長すぎます: {path}",
        IOException => $"開けません: {path}（{ex.Message}）",
        _ => $"開けません: {ex.Message}",
    };

    /// <summary>アドレス欄に入力された文字を解釈して移動する（Enter）。</summary>
    internal void GoToTyped(string typed)
    {
        var text = typed.Trim().Trim('"').Trim();
        if (text.Length == 0) return;   // 空のときは何もしない（今のフォルダーのまま）
        if (text.Equals("このPC", StringComparison.OrdinalIgnoreCase) || IsPc(text)) { Navigate(PcPath); return; }
        if (CleanPath(text) is not { } clean) { StatusText.Text = $"パスに使えない文字が含まれています: {text}"; return; }
        Navigate(Directory.Exists(clean) || File.Exists(clean) ? FixCase(clean) : clean);
    }
}
