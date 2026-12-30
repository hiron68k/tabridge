namespace Tabridge;

// 元に戻す（Ctrl+Z）／やり直す（Ctrl+Y、Ctrl+Shift+Z）。履歴の中身は UndoHistory.cs。
// このアプリが行った名前の変更・移動（ドラッグ＆ドロップ、切り取り→貼り付け）・コピー・削除（ごみ箱へ）を記録する。
// 削除と貼り付けは、シェルの動詞に任せず、アプリ側で実行する（何が起きたかを把握するため）。
public sealed partial class MainWindow
{
    private const int UndoLimit = 100;

    private readonly List<UndoAction> _undoStack = [];
    private readonly List<UndoAction> _redoStack = [];
    private bool _historyBusy;

    /// <summary>操作を履歴に積む。新しい操作をしたら、やり直しの履歴は捨てる。</summary>
    private void RecordUndo(UndoAction? action)
    {
        if (action is null) return;
        _undoStack.Add(action);
        if (_undoStack.Count > UndoLimit) _undoStack.RemoveAt(0);
        _redoStack.Clear();
    }

    /// <summary>
    /// 直前の操作を元に戻す（undo=true）／やり直す（false）。実行したら true。
    /// 失敗した操作は履歴から外す（同じ失敗を繰り返さないため）。
    /// </summary>
    internal async Task<bool> RunHistoryAsync(bool undo)
    {
        if (_historyBusy) return false;
        var from = undo ? _undoStack : _redoStack;
        var to = undo ? _redoStack : _undoStack;
        if (from.Count == 0)
        {
            StatusText.Text = undo ? "元に戻す操作はありません" : "やり直す操作はありません";
            return false;
        }

        var action = from[^1];
        from.RemoveAt(from.Count - 1);
        _historyBusy = true;
        string? error;
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            StatusText.Text = $"{action.Label}を{(undo ? "元に戻して" : "やり直して")}います…";
            StopWatcher(); // 中のフォルダーを見張っていると、フォルダーを戻せない（このあとの読み直しで付け直す）
            error = await Task.Run(() => undo ? action.Undo(hwnd) : action.Redo(hwnd));
            if (error is null) to.Add(action);
            foreach (var (oldPath, newPath) in action.Relocations(undo))
            {
                // 実際に移ったフォルダーだけ、開いているタブとツリーを付け替える
                if (!Directory.Exists(newPath) || (Directory.Exists(oldPath) && !string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))) continue;
                RemapTabPaths(oldPath, newPath);
                if (action is RenameAction) TreeRenamed(oldPath, newPath);
            }

            UpdateTreeNow();
            await RefreshAsync(keepView: true);
            SelectPaths(action.Selection);
            StatusText.Text = error is null
                ? $"{(undo ? "元に戻しました" : "やり直しました")}: {action.Label}"
                : $"{(undo ? "元に戻せませんでした" : "やり直せませんでした")}: {error}";
        }
        finally
        {
            _historyBusy = false;
        }
        return error is null;
    }

    /// <summary>今の一覧にあるものだけ選択状態にする（元に戻した項目を見つけやすくする）。</summary>
    private void SelectPaths(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || FileList.ItemsSource is not IEnumerable<FileEntry> entries) return;
        var wanted = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hits = entries.Where(e => wanted.Contains(e.FullPath)).ToList();
        if (hits.Count == 0) return;
        FileList.SelectedItems.Clear();
        foreach (var hit in hits) FileList.SelectedItems.Add(hit);
        FollowItem(hits[0]);
    }

    /// <summary>並びの中で移動した項目が見える位置へスクロールする（見えていれば動かさない）。</summary>
    private void FollowItem(FileEntry entry)
    {
        var entries = FileList.ItemsSource;
        // 読み直し後のスクロール位置の復元（Low）より後に行う
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_windowClosed || _editing is not null || !ReferenceEquals(FileList.ItemsSource, entries)) return;
            FileList.UpdateLayout();
            FileList.ScrollIntoView(entry);
            if (!FocusIsIn(FileList)) return; // 続けてキーで操作できるように、行へフォーカスを移す
            FileList.UpdateLayout();
            (FileList.ContainerFromItem(entry) as Microsoft.UI.Xaml.Controls.ListViewItem)?.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        });
    }

    /// <summary>項目をごみ箱へ移す（Delete キー、右クリックの「削除」）。</summary>
    internal async Task<bool> DeleteAsync(List<string> paths)
    {
        paths = paths.Where(UndoAction.Exists).ToList();
        if (paths.Count == 0) return false;

        // 削除したあと次の項目を選ぶため、削除前の並びを覚えておく（削除中に見張りが読み直して選択が消えることがある）
        var state = CurrentState;
        var folder = state?.Path;
        var before = (FileList.ItemsSource as IEnumerable<FileEntry>)?.Select(e => e.FullPath).ToList() ?? [];
        var targets = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var deletingSelected = FileList.SelectedItems.OfType<FileEntry>().Any(e => targets.Contains(e.FullPath));

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        StatusText.Text = $"{paths.Count} 個の項目を削除しています…";
        var (completed, action) = await Task.Run(() => FileDeletion.Run(hwnd, paths));
        RecordUndo(action);
        UpdateTreeNow();
        await RefreshAsync(keepView: true);
        if (deletingSelected && CurrentState == state && state?.Path == folder) SelectNextAfterDelete(before, targets);
        if (!completed) StatusText.Text = "削除は完了しませんでした（中断またはエラー）";
        return completed;
    }

    /// <summary>
    /// 削除された項目の次（無ければ手前）の項目を選んで、見える位置へ。続けてキーで操作できるようにフォーカスも移す。
    /// 削除が取り消されて何も消えていないときは、選択をそのままにする。
    /// </summary>
    private void SelectNextAfterDelete(List<string> before, HashSet<string> targets)
    {
        if (FileList.ItemsSource is not List<FileEntry> entries) return;
        var now = entries.ToDictionary(e => e.FullPath, StringComparer.OrdinalIgnoreCase);
        bool Gone(string p) => targets.Contains(p) && !now.ContainsKey(p);

        var last = before.FindLastIndex(Gone);
        if (last < 0) return;
        var path = before.Skip(last + 1).FirstOrDefault(now.ContainsKey)
            ?? before.Take(last).LastOrDefault(now.ContainsKey);
        if (path is null) return;

        var next = now[path];
        FileList.SelectedItems.Clear();
        FileList.SelectedItems.Add(next);
        // 読み直し後のスクロール位置の復元（Low）より後に行う
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!ReferenceEquals(FileList.ItemsSource, entries)) return;
            FileList.ScrollIntoView(next);
            FileList.UpdateLayout();
            (FileList.ContainerFromItem(next) as Microsoft.UI.Xaml.Controls.ListViewItem)?.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        });
    }

    /// <summary>クリップボードのファイルを、指定のフォルダーへ貼り付ける（コピーか切り取りかはクリップボードの指定に従う）。</summary>
    internal async Task<bool> PasteAsync(string folder)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (ClipboardFiles.Read(hwnd) is not var (paths, move))
        {
            if (ClipboardFiles.HasImageOnly()) return await PasteImageAsync(folder);
            StatusText.Text = "貼り付けるファイルや画像がクリップボードにありません";
            return false;
        }

        var sources = paths.Where(UndoAction.Exists).ToList();
        if (move) sources = sources.Where(p => FileOperations.IsMeaningful(p, folder)).ToList(); // 同じ場所への移動は何も起きない
        if (sources.Count == 0) return false;

        var completed = await TransferAsync(sources, folder, move);
        if (completed && move) ClipboardFiles.Clear(hwnd); // 切り取ったものは、貼り付けたら使い切り
        return completed;
    }

    // ---- テストモード用 ----

    internal object TestUndoState() => new
    {
        undo = _undoStack.Count,
        redo = _redoStack.Count,
        next = _undoStack.Count > 0 ? _undoStack[^1].Label : null,
        nextRedo = _redoStack.Count > 0 ? _redoStack[^1].Label : null,
    };
}
