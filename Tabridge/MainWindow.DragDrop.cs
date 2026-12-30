using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;
using Windows.Storage;

namespace Tabridge;

// ドラッグ＆ドロップ: 一覧からドラッグし、一覧の中のフォルダー／フォルダーツリー／フォルダータブへドロップして
// コピー・移動する。エクスプローラーなど他アプリとのやり取りにも対応する。
// 既定: 同じドライブなら移動、違うドライブならコピー。Ctrl でコピー、Shift で移動。
public sealed partial class MainWindow
{
    /// <summary>アプリ内でドラッグ中のパス（他アプリからのドラッグでは null）。</summary>
    private List<string>? _dragPaths;

    // ---- ドラッグ元（ファイル一覧）----

    private void FileList_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (_bandActive) { e.Cancel = true; return; } // 範囲選択中（行の右の空きから始めた）は、ファイルのドラッグにしない
        var paths = e.Items.OfType<FileEntry>().Select(x => x.FullPath).ToList();
        _dragPaths = paths;
        FolderTabs.CanReorderTabs = false; // ファイルのドラッグ中は、タブが並べ替えの隙間を作って逃げないように
        GroupTabs.CanReorderTabs = false;
        FillDragData(e.Data, paths);
    }

    /// <summary>ドラッグするデータ（アプリ内の処理用のパスと、他アプリへ渡すファイル）を詰める。左ドラッグ・右ドラッグで共通。</summary>
    private static void FillDragData(DataPackage data, List<string> paths)
    {
        data.RequestedOperation = DataPackageOperation.Copy | DataPackageOperation.Move;
        // MPC-BE は WinUI が渡すファイル（CF_HDROP）では「improper argument」のエラーになる。先に読まれる URL の形式でも
        // パスを渡すと開ける。URL は1つしか持てないので、動画・音声を1つだけドラッグするときに限る
        if (paths is [var one] && IsPlayable(one)) data.SetData("UniformResourceLocatorW", one);

        // 他アプリ（エクスプローラーなど）へ渡すファイル。必要になった時に作る
        data.SetDataProvider(StandardDataFormats.StorageItems, async request =>
        {
            var deferral = request.GetDeferral();
            try
            {
                var items = new List<IStorageItem>();
                foreach (var path in paths)
                {
                    if (Directory.Exists(path)) items.Add(await StorageFolder.GetFolderFromPathAsync(path));
                    else if (File.Exists(path)) items.Add(await StorageFile.GetFileFromPathAsync(path));
                }
                request.SetData(items);
            }
            finally
            {
                deferral.Complete();
            }
        });
    }

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".oga", ".opus", ".wma" };

    internal static bool IsPlayable(string path)
        => IconService.IsVideo(path) || AudioExtensions.Contains(Path.GetExtension(path));

    private void FileList_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        _dragPaths = null;
        FolderTabs.CanReorderTabs = true;
        GroupTabs.CanReorderTabs = true;
        UnlockTabReorderAfterExternalDrag();
        StopTabHover();
        ClearDropMark();
    }

    // ---- ドロップ先（一覧 / ツリー / タブ）----

    private void FileList_DragOver(object sender, DragEventArgs e)
    {
        StopTabHover();
        AcceptDrag(e, FolderUnder(e) ?? CurrentState?.Path);
    }

    private async void FileList_Drop(object sender, DragEventArgs e)
        => await DropAsync(e, FolderUnder(e) ?? CurrentState?.Path);

    // プレビューペイン: 今のフォルダー（タブのルート）へ入れる
    private void PreviewPane_DragOver(object sender, DragEventArgs e)
    {
        StopTabHover();
        AcceptDrag(e, CurrentState?.Path);
    }

    private async void PreviewPane_Drop(object sender, DragEventArgs e)
        => await DropAsync(e, CurrentState?.Path);

    // 受け口は TreeView ではなく項目の中身（テンプレート）に置く。TreeViewItem がドラッグの通知を止めるので、
    // TreeView に付けると行と行の隙間でしか呼ばれず、左ドラッグで落とせなかった
    private void FolderTree_DragOver(object sender, DragEventArgs e)
    {
        StopTabHover();
        AcceptDrag(e, TreeFolderUnder(e));
    }

    private async void FolderTree_Drop(object sender, DragEventArgs e)
        => await DropAsync(e, TreeFolderUnder(e));

    // フォルダータブ: TabView が自前でドラッグ（並べ替え）を扱うため、各タブではなく TabView のイベントで受ける。
    // ファイルのドラッグでなければ何もしない（タブの並べ替えを邪魔しない）。
    private void FolderTabs_DragOver(object sender, DragEventArgs e)
    {
        if (!IsFileDrag(e)) return;
        LockTabReorderForExternalDrag();
        ReapplyLockedTabWidths();
        AcceptDrag(e, TabFolderUnder(e));
        TrackTabHover(e);
    }

    // タブの上にファイルを重ねたまま少し待つと、そのタブを開く（開いた一覧へそのままドロップできる）
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _tabHoverTimer;
    private TabViewItem? _tabHover;

    private void TrackTabHover(DragEventArgs e)
    {
        TabViewItem? tab = null;
        foreach (var element in ElementsUnder(e))
        {
            for (var o = element; o is not null && tab is null; o = VisualTreeHelper.GetParent(o))
                if (o is TabViewItem t) tab = t;
            if (tab is not null) break;
        }
        if (tab == _tabHover) return;
        StopTabHover();
        if (tab is null || ReferenceEquals(tab, FolderTabs.SelectedItem) || ReferenceEquals(tab, GroupTabs.SelectedItem)) return;
        _tabHover = tab;
        _tabHoverTimer = DispatcherQueue.CreateTimer();
        _tabHoverTimer.Interval = TimeSpan.FromMilliseconds(500);
        _tabHoverTimer.IsRepeating = false;
        _tabHoverTimer.Tick += (_, _) =>
        {
            var target = _tabHover;
            StopTabHover();
            // タブでも一覧でもない所（ステータスバーやウィンドウの外）へ移ると、どの受け口も呼ばれず止まらないので、ここで確かめる
            if (target is null || !IsCursorOver(target)) return;
            ClearDropMark();
            if (target.Tag is WorkGroup) OpenGroupWhileDragging(target);
            else FolderTabs.SelectedItem = target;
        };
        _tabHoverTimer.Start();
    }

    /// <summary>マウスが今その部品の上にあるか。</summary>
    private bool IsCursorOver(FrameworkElement element)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!GetCursorPos(out var at) || PointInWindow(hwnd, at.X, at.Y) is not { } point) return false;
        foreach (var hit in VisualTreeHelper.FindElementsInHostCoordinates(point, Root))
            for (var o = (DependencyObject?)hit; o is not null; o = VisualTreeHelper.GetParent(o))
                if (o == element) return true;
        return false;
    }

    private void OpenGroupWhileDragging(TabViewItem group)
    {
        GroupTabs.SelectedItem = group;
        // 入れ替わったフォルダータブも、ドラッグが終わるまで今の幅に固定する
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_lockedTabWidths is null) return;
            foreach (var tab in FolderTabs.TabItems.OfType<TabViewItem>())
                _lockedTabWidths.TryAdd(tab, tab.ActualWidth);
        });
    }

    private void StopTabHover()
    {
        _tabHoverTimer?.Stop();
        _tabHoverTimer = null;
        _tabHover = null;
    }

    // 他アプリ（エクスプローラー等）からのファイルのドラッグがタブの上に来たら、タブの並べ替えを止める。
    // 止めないと、ドロップ先の隙間を作るためにタブ全体が狭くなる（タブがウィンドウいっぱいのとき目立つ）。
    // アプリ内のドラッグは FileList_DragItemsStarting で止めている。ドラッグが終わって最初のマウスの動きで元に戻す。
    private bool _externalDragLock;

    private void LockTabReorderForExternalDrag()
    {
        if (_externalDragLock) return;
        _externalDragLock = true;
        FolderTabs.CanReorderTabs = false;
        FolderTabs.CanDragTabs = false;
        GroupTabs.CanReorderTabs = false;
        // 外部のドラッグがタブの上に来ると、TabView が「1つ余分に」あるものとして幅を決め直し、全タブが狭くなる
        // （並べ替えを止めても変わらなかった）。ドラッグの間は、入る前の幅に固定する
        _lockedTabWidths = FolderTabs.TabItems.Concat(GroupTabs.TabItems).OfType<TabViewItem>()
            .ToDictionary(t => t, t => t.ActualWidth);
    }

    private Dictionary<TabViewItem, double>? _lockedTabWidths;

    private void ReapplyLockedTabWidths()
    {
        if (_lockedTabWidths is null) return;
        foreach (var (tab, width) in _lockedTabWidths)
            if (width > 0 && Math.Abs(tab.Width - width) > 0.5) tab.Width = width;
    }

    private void InitExternalDragUnlock()
    {
        Root.AddHandler(UIElement.PointerMovedEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => { UnlockTabReorderAfterExternalDrag(); ClearDropMark(); }), true);
        // ウィンドウのどこにでも他アプリからのファイルのドラッグが入ったら、タブの上に来る前に並べ替えを止めておく
        // （タブの上で止めても、すでにできた隙間は消えない）
        Root.AllowDrop = true;
        Root.AddHandler(UIElement.DragEnterEvent, new DragEventHandler((_, e) =>
        {
            if (IsFileDrag(e)) LockTabReorderForExternalDrag();
        }), true);
        Root.AddHandler(UIElement.DragOverEvent, new DragEventHandler((_, _) => ReapplyLockedTabWidths()), true);
    }

    private void UnlockTabReorderAfterExternalDrag()
    {
        if (!_externalDragLock) return;
        _externalDragLock = false;
        ReapplyLockedTabWidths(); // 固定していた幅に戻してから手放す（以降は TabView が決める）
        _lockedTabWidths = null;
        FolderTabs.CanReorderTabs = true;
        FolderTabs.CanDragTabs = true;
        GroupTabs.CanReorderTabs = true;
    }

    private async void FolderTabs_Drop(object sender, DragEventArgs e)
    {
        StopTabHover();
        ClearDropMark();
        UnlockTabReorderAfterExternalDrag();
        if (IsFileDrag(e)) await DropAsync(e, TabFolderUnder(e));
    }

    private bool IsFileDrag(DragEventArgs e)
        => _dragPaths is not null || e.DataView.Contains(StandardDataFormats.StorageItems);

    /// <summary>ポインター下のフォルダータブのパス。</summary>
    private string? TabFolderUnder(DragEventArgs e)
    {
        foreach (var element in ElementsUnder(e))
            for (var o = element; o is not null; o = VisualTreeHelper.GetParent(o))
                if (o is TabViewItem { Tag: FolderTabState state })
                    return state.Path;
        return null;
    }

    /// <summary>ポインター下にある要素（上にあるものから順）。DragEventArgs.OriginalSource は当てにならないため座標で調べる。</summary>
    private IEnumerable<DependencyObject> ElementsUnder(DragEventArgs e)
        => VisualTreeHelper.FindElementsInHostCoordinates(e.GetPosition(null), Root);

    /// <summary>ポインター下の一覧の行がフォルダーなら、そのパス。</summary>
    private string? FolderUnder(DragEventArgs e)
    {
        // 列の右側の空き（行は横いっぱいに広がっている）では、行ではなく今のフォルダーへ入れる
        if (!_tileView && e.GetPosition(FileList).X > ListRight) return null;
        foreach (var element in ElementsUnder(e))
            for (var o = element; o is not null; o = VisualTreeHelper.GetParent(o))
                if (o is ListViewItem { Content: FileEntry { IsDirectory: true } entry })
                    return entry.FullPath;
        return null;
    }

    /// <summary>ポインター下のツリーのノードのパス。</summary>
    private string? TreeFolderUnder(DragEventArgs e)
    {
        foreach (var element in ElementsUnder(e))
            for (var o = element; o is not null; o = VisualTreeHelper.GetParent(o))
                if (o is TreeViewItem container && FolderTree.NodeFromContainer(container)?.Content is TreeItem item)
                    return item.Path;
        return null;
    }

    // ---- 共通処理 ----

    /// <summary>この組み合わせのとき「移動」にするか（false なら「コピー」）。</summary>
    internal static bool ShouldMove(DragDropModifiers modifiers, IReadOnlyList<string>? sources, string dest)
    {
        if (modifiers.HasFlag(DragDropModifiers.Shift)) return true;
        if (modifiers.HasFlag(DragDropModifiers.Control)) return false;
        return sources is { Count: > 0 } && FileOperations.SameRoot(sources[0], dest);
    }

    /// <summary>
    /// 左ドラッグで、元と同じフォルダーへ落としたか（何もしない。エクスプローラーと同じで、コピーは Ctrl を押したときだけ）。
    /// </summary>
    internal static bool IsNoOpDrop(DragDropModifiers modifiers, IReadOnlyList<string>? sources, string dest)
        => !modifiers.HasFlag(DragDropModifiers.Control)
            && sources is { Count: > 0 } && sources.All(s => !FileOperations.IsMeaningful(s, dest));

    private void AcceptDrag(DragEventArgs e, string? dest)
    {
        if (IsVirtualView(dest)) dest = null; // 「PC」・ブックマークにはドロップできない
        var hasItems = _dragPaths is not null || e.DataView.Contains(StandardDataFormats.StorageItems);
        // アプリ内のドラッグなら、意味のない操作（自分自身の中など）は受け付けない
        var meaningful = _dragPaths?.Any(p => FileOperations.IsMeaningful(p, dest ?? "", move: false)) ?? true; // コピーなら同じフォルダーでも意味がある
        if (dest is null || !hasItems || !meaningful)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            ClearDropMark();
            return;
        }

        var position = e.GetPosition(Root);
        var (targetPath, target) = DropTargetAt(position);
        // 行き先がその要素のフォルダーのときだけ強調する（今のフォルダーに入るだけの所は出さない）
        MarkDrop(string.Equals(targetPath, dest, StringComparison.OrdinalIgnoreCase) ? target : null, position);

        if (_dragPaths is null) _externalRightDrag = e.Modifiers.HasFlag(DragDropModifiers.RightButton);
        if (IsRightDrag(e))
        {
            e.AcceptedOperation = DataPackageOperation.Copy | DataPackageOperation.Move;
            e.DragUIOverride.Caption = $"{FolderName(dest)} へ（メニューで選ぶ）";
            e.DragUIOverride.IsCaptionVisible = true;
            return;
        }
        if (IsNoOpDrop(e.Modifiers, _dragPaths, dest))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            ClearDropMark();
            return;
        }
        var move = ShouldMove(e.Modifiers, _dragPaths, dest);
        e.AcceptedOperation = move ? DataPackageOperation.Move : DataPackageOperation.Copy;
        e.DragUIOverride.Caption = $"{FolderName(dest)} へ{(move ? "移動" : "コピー")}";
        e.DragUIOverride.IsCaptionVisible = true;
    }

    private async Task DropAsync(DragEventArgs e, string? dest)
    {
        ClearDropMark();
        if (dest is null || IsVirtualView(dest)) return;
        var deferral = e.GetDeferral();
        Func<Task>? afterDrag = null; // ドラッグを終わらせてから行うコピー・移動
        try
        {
            var internalDrag = _dragPaths is not null;
            var sources = _dragPaths?.ToList();
            if (sources is null && e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                var items = await e.DataView.GetStorageItemsAsync();
                sources = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
            }
            var right = IsRightDrag(e);
            var pos = e.GetPosition(Root);
            sources = sources?.Where(p => FileOperations.IsMeaningful(p, dest, move: false)).ToList();
            if (sources is not { Count: > 0 }) return;

            if (_rightDrag)
            {
                // このアプリからの右ドラッグ（ShellDrag）は、ドラッグが終わってから、離した位置を調べて処理する（RightDrag.cs）。
                // ここでは何もしない（メニューを待つと互いに待ち合って固まる）
                e.AcceptedOperation = DataPackageOperation.Copy;
                return;
            }

            bool move;
            if (right)
            {
                // 右ドラッグ: 離した所にメニューを出して、コピーか移動かを選ぶ（エクスプローラーと同じ）
                var canMove = sources.Any(p => FileOperations.IsMeaningful(p, dest));
                var choice = await AskCopyOrMoveAsync(pos, canMove);
                // 選んだ結果をドラッグ元へ返す（取り消し・コピーなのに「移動」と受け取って元を消さないように）
                if (choice is not true) e.AcceptedOperation = choice is null ? DataPackageOperation.None : DataPackageOperation.Copy;
                if (choice is null) return;
                move = choice.Value;
            }
            else
            {
                if (IsNoOpDrop(e.Modifiers, sources, dest))
                {
                    e.AcceptedOperation = DataPackageOperation.None; // 他のアプリに「移動した」と受け取らせない
                    return;
                }
                move = ShouldMove(e.Modifiers, sources, dest);
                if (move) sources = sources.Where(p => FileOperations.IsMeaningful(p, dest)).ToList();
                if (sources.Count == 0) return;
            }

            if (!CanFinishDragFirst(internalDrag, sources))
            {
                await TransferAsync(sources, dest, move);
                return;
            }
            // 移動はこちらで行う。「移動」と返すと、ドラッグ元が移動中のファイルを消してしまうことがある
            if (!internalDrag) e.AcceptedOperation = DataPackageOperation.Copy;
            afterDrag = () => TransferAsync(sources, dest, move);
        }
        finally
        {
            deferral.Complete();
        }
        // ドラッグ中の絵は、ドロップの処理が終わるまで他のアプリより手前に残る。コピーを待つ前に終わらせる
        if (afterDrag is not null) await afterDrag();
    }

    /// <summary>
    /// コピー・移動を始める前に、ドラッグを終わらせてよいか。他のアプリが一時フォルダーに作ったファイル
    /// （圧縮ソフトからのドラッグなど）は、ドラッグが終わると消されることがあるので、コピーを終えるまで待たせる。
    /// </summary>
    internal static bool CanFinishDragFirst(bool internalDrag, IReadOnlyList<string> sources)
    {
        if (internalDrag) return true;
        var temp = Path.TrimEndingDirectorySeparator(Path.GetTempPath()) + Path.DirectorySeparatorChar;
        return !sources.Any(s => Path.GetFullPath(s).StartsWith(temp, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>このアプリからの右ドラッグを落とした所でメニューを出し、選んだ操作をする。</summary>
    private async Task AskAndTransferAsync(List<string> sources, string dest, Windows.Foundation.Point pos)
    {
        var choice = await AskCopyOrMoveAsync(pos, sources.Any(p => FileOperations.IsMeaningful(p, dest)));
        if (choice is not { } move) return;
        if (move) sources = sources.Where(p => FileOperations.IsMeaningful(p, dest)).ToList();
        if (sources.Count > 0) await TransferAsync(sources, dest, move);
    }

    /// <summary>ファイルをコピー／移動して一覧を更新する（ドロップ時とテスト用の操作で共通）。</summary>
    private async Task<bool> TransferAsync(List<string> sources, string dest, bool move)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        StatusText.Text = $"{sources.Count} 個の項目を{(move ? "移動" : "コピー")}しています…";
        // 時間がかかる場合があるため UI スレッドの外で実行する（進行状況はシェルが表示する）
        var (completed, action) = await Task.Run(() => FileTransfer.Run(hwnd, sources, dest, move));
        RecordUndo(action);
        if (action is MoveAction moved) FollowMovedFolders(moved.Relocations(undo: false));
        UpdateTreeNow();
        await RefreshAsync();
        // 今表示しているフォルダーに入ったものは、選択して見える位置へ
        var added = action switch { MoveAction m => m.Dests, CopyAction c => c.Created, _ => null };
        if (added is { Count: > 0 } && CurrentState is { } cur
            && string.Equals(cur.Path.TrimEnd('\\'), dest.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            SelectPaths(added);
        else if (completed && added is { Count: > 0 })
            StatusText.Text = $"{added.Count} 個の項目を「{FolderName(dest)}」へ{(move ? "移動" : "コピー")}しました"; // 一覧に出ない移動先（フォルダー行・別のタブ）を知らせる
        if (!completed) StatusText.Text = "操作は完了しませんでした（中断またはエラー）";
        return completed;
    }
}
