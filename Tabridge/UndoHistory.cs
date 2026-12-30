namespace Tabridge;

// 元に戻す（Ctrl+Z）／やり直す（Ctrl+Y）の履歴。エクスプローラーの履歴には載らないので、アプリ自身が持つ。
// 記録するのは、このアプリが行った名前の変更・移動・コピー・削除。履歴はメモリ上だけで、アプリを閉じると消える。
//
// 元に戻せない（記録しない）もの:
//   - 同名があって上書きした／「別名で残す」を選んだ移動（何が何に当たるか確実に分からないため。単独の項目なら記録する）
//   - ごみ箱に入らなかった削除（ネットワークドライブ、ごみ箱に入らない大きさ、Shift+Delete など）

/// <summary>1回の操作。実行は UI スレッドの外から呼ばれる（時間がかかるため）。失敗は理由の文字列で返す（成功は null）。</summary>
public abstract class UndoAction
{
    /// <summary>画面に出す説明（「名前の変更（a → b）」など）。</summary>
    public abstract string Label { get; }

    /// <summary>元に戻したあと／やり直したあとに、選択状態にするパス。</summary>
    public IReadOnlyList<string> Selection { get; protected set; } = [];

    /// <summary>元に戻す／やり直すで場所が変わる項目（開いているタブのパスを付け替えるのに使う）。</summary>
    public virtual IEnumerable<(string From, string To)> Relocations(bool undo) => [];

    public abstract string? Undo(IntPtr hwnd);
    public abstract string? Redo(IntPtr hwnd);

    internal static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    internal static string NameOf(string path) => Path.GetFileName(path.TrimEnd('\\', '/'));

    /// <summary>1つの項目を移動（名前の変更を含む）する。成功なら null。同じドライブなら即時、違えばシェルの移動。</summary>
    internal static string? MoveItem(IntPtr hwnd, string from, string to)
    {
        if (!Exists(from)) return $"「{NameOf(from)}」が見つかりません";
        var caseOnly = string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && Exists(to)) return $"同じ名前がすでにあります: {NameOf(to)}";
        try
        {
            var parent = Path.GetDirectoryName(to.TrimEnd('\\', '/'));
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            if (FileOperations.SameRoot(from, to))
            {
                if (Directory.Exists(from)) Directory.Move(from, to);
                else File.Move(from, to);
            }
            else if (!FileOperations.MoveTo(hwnd, from, to))
            {
                return $"「{NameOf(from)}」を移動できませんでした";
            }
            BookmarkStore.Moved(from, to);   // ブックマークした動画の移動・名前変更に追従
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"「{NameOf(from)}」を移動できません: {ex.Message}";
        }
    }

    internal static string? JoinErrors(List<string> errors) => errors.Count == 0 ? null : string.Join(" / ", errors);
}

/// <summary>名前の変更。</summary>
public sealed class RenameAction(string oldPath, string newPath) : UndoAction
{
    public override string Label => $"名前の変更（{NameOf(oldPath)} → {NameOf(newPath)}）";

    public override IEnumerable<(string From, string To)> Relocations(bool undo)
        => [undo ? (newPath, oldPath) : (oldPath, newPath)];

    public override string? Undo(IntPtr hwnd)
    {
        var error = MoveItem(hwnd, newPath, oldPath);
        if (error is null) Selection = [oldPath];
        return error;
    }

    public override string? Redo(IntPtr hwnd)
    {
        var error = MoveItem(hwnd, oldPath, newPath);
        if (error is null) Selection = [newPath];
        return error;
    }
}

/// <summary>移動（ドラッグ＆ドロップ、切り取り→貼り付け）。pairs は（元の場所, 移動後の場所）。</summary>
public sealed class MoveAction(List<(string Source, string Dest)> pairs) : UndoAction
{
    /// <summary>移動後のパス。</summary>
    public IReadOnlyList<string> Dests => pairs.Select(p => p.Dest).ToList();

    public override IEnumerable<(string From, string To)> Relocations(bool undo)
        => pairs.Select(p => undo ? (p.Dest, p.Source) : (p.Source, p.Dest));

    public override string Label => pairs.Count == 1
        ? $"移動（{NameOf(pairs[0].Source)}）"
        : $"{pairs.Count} 個の項目の移動";

    public override string? Undo(IntPtr hwnd)
    {
        var errors = new List<string>();
        var restored = new List<string>();
        foreach (var (source, dest) in pairs)
        {
            var error = MoveItem(hwnd, dest, source);
            if (error is null) restored.Add(source); else errors.Add(error);
        }
        Selection = restored;
        return JoinErrors(errors);
    }

    public override string? Redo(IntPtr hwnd)
    {
        var errors = new List<string>();
        var moved = new List<string>();
        foreach (var (source, dest) in pairs)
        {
            var error = MoveItem(hwnd, source, dest);
            if (error is null) moved.Add(dest); else errors.Add(error);
        }
        Selection = moved;
        return JoinErrors(errors);
    }
}

/// <summary>コピー（ドラッグ＆ドロップ、コピー→貼り付け）。元に戻すと、できたコピーをごみ箱へ移す。</summary>
public sealed class CopyAction(List<string> sources, string destFolder, List<string> created) : UndoAction
{
    public List<string> Created { get; private set; } = created;

    public override string Label => Created.Count == 1
        ? $"コピー（{NameOf(Created[0])}）"
        : $"{Created.Count} 個の項目のコピー";

    public override string? Undo(IntPtr hwnd)
    {
        var existing = Created.Where(Exists).ToList();
        if (existing.Count == 0) return "コピーしたものが見つかりません";
        Selection = [];
        return FileOperations.Delete(hwnd, existing) ? null : "コピーしたものを削除できませんでした";
    }

    public override string? Redo(IntPtr hwnd)
    {
        var present = sources.Where(Exists).ToList();
        if (present.Count == 0) return "コピー元が見つかりません";
        var (completed, action) = FileTransfer.Run(hwnd, present, destFolder, move: false);
        if (action is CopyAction copy)
        {
            Created = copy.Created; // 同名があれば別の名前になるので、できたものを取り直す
            Selection = copy.Created;
        }
        return completed ? null : "コピーは完了しませんでした";
    }
}

/// <summary>削除（ごみ箱へ）。元に戻すと、ごみ箱から元の場所へ戻す。</summary>
public sealed class DeleteAction(List<string> paths) : UndoAction
{
    public override string Label => paths.Count == 1 ? $"削除（{NameOf(paths[0])}）" : $"{paths.Count} 個の項目の削除";

    public override string? Undo(IntPtr hwnd)
    {
        var errors = new List<string>();
        var restored = new List<string>();
        foreach (var path in paths)
        {
            var error = RecycleBin.Restore(path);
            if (error is null) restored.Add(path); else errors.Add(error);
        }
        Selection = restored;
        return JoinErrors(errors);
    }

    public override string? Redo(IntPtr hwnd)
    {
        var present = paths.Where(Exists).ToList();
        if (present.Count == 0) return "削除するものが見つかりません";
        Selection = [];
        return FileOperations.Delete(hwnd, present) ? null : "削除は完了しませんでした";
    }
}

/// <summary>コピー／移動を実行して、何ができたかを記録した <see cref="UndoAction"/> を返す。</summary>
public static class FileTransfer
{
    /// <summary>
    /// <paramref name="sources"/> を <paramref name="destFolder"/> へコピー／移動する。時間がかかるので UI スレッド以外から呼ぶこと。
    /// 完了したか（中断されなかったか）と、元に戻せる操作（何も起きなかった・確定できなかったときは null）を返す。
    /// </summary>
    public static (bool Completed, UndoAction? Action) Run(IntPtr hwnd, List<string> sources, string destFolder, bool move)
    {
        // フォルダーの中身を前後で比べて、新しくできたものを知る
        var before = NamesIn(destFolder);
        var completed = FileOperations.Transfer(hwnd, sources, destFolder, move);
        var after = NamesIn(destFolder);
        var createdNames = after.Where(n => !before.Contains(n)).ToList();

        if (!move)
        {
            var created = createdNames.Select(n => Path.Combine(destFolder, n)).ToList();
            return (completed, created.Count > 0 ? new CopyAction(sources, destFolder, created) : null);
        }

        // 移動: 元の項目と移動後の項目を対応付ける。同名の項目がなかったものだけ確実に対応が取れる
        var pairs = new List<(string Source, string Dest)>();
        var unmatched = new List<string>();
        foreach (var source in sources)
        {
            var name = Path.GetFileName(source.TrimEnd('\\', '/'));
            var dest = Path.Combine(destFolder, name);
            var gone = !UndoAction.Exists(source);
            if (gone && !before.Contains(name) && after.Contains(name)) pairs.Add((source, dest));
            else if (gone) unmatched.Add(source);
        }
        // 同名があって別名になった場合は、1件だけなら対応が分かる
        var used = pairs.Select(p => Path.GetFileName(p.Dest)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var leftover = createdNames.Where(n => !used.Contains(n)).ToList();
        if (unmatched.Count == 1 && leftover.Count == 1)
            pairs.Add((unmatched[0], Path.Combine(destFolder, leftover[0])));

        if (move) foreach (var (src, dst) in pairs) BookmarkStore.Moved(src, dst);   // ブックマークした動画の移動に追従
        return (completed, pairs.Count > 0 ? new MoveAction(pairs) : null);
    }

    private static HashSet<string> NamesIn(string folder)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder)) names.Add(Path.GetFileName(entry));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return names;
    }
}

/// <summary>削除（ごみ箱へ）を実行して、ごみ箱に入ったものを記録した <see cref="UndoAction"/> を返す。</summary>
public static class FileDeletion
{
    public static (bool Completed, UndoAction? Action) Run(IntPtr hwnd, List<string> paths)
    {
        var started = DateTime.UtcNow.AddSeconds(-2);
        var completed = FileOperations.Delete(hwnd, paths);
        // 実際にごみ箱に入ったものだけ（ごみ箱に入らず完全に削除されたものは戻せない）
        var recycled = paths.Where(p => !UndoAction.Exists(p) && RecycleBin.Find(p, started) is not null).ToList();
        return (completed, recycled.Count > 0 ? new DeleteAction(recycled) : null);
    }
}

/// <summary>クリップボードの画像の保存。元に戻すとごみ箱へ、やり直すと同じ内容でもう一度書く。</summary>
public sealed class SaveImageAction(string path, byte[] data) : UndoAction
{
    public override string Label => $"画像の保存（{NameOf(path)}）";

    public override string? Undo(IntPtr hwnd)
    {
        if (!File.Exists(path)) return "保存した画像が見つかりません";
        Selection = [];
        return FileOperations.Delete(hwnd, [path]) ? null : "保存した画像を削除できませんでした";
    }

    public override string? Redo(IntPtr hwnd)
    {
        if (Exists(path)) return "同じ名前がすでにあります";
        try { File.WriteAllBytes(path, data); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
        Selection = [path];
        return null;
    }
}
