using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace Tabridge;

// 右クリックメニュー: エクスプローラーと同じシェルのメニュー（ShellMenu）を出す。
// 名前の変更とフォルダーを開く操作だけは、このアプリの中で処理する。
public sealed partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);

    private void InitContextMenu()
    {
        FileList.RightTapped += FileList_RightTapped;
        FolderTree.RightTapped += FolderTree_RightTapped;
    }

    private void FileList_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        var state = CurrentState;
        if (state is null) return;

        var paths = new List<string>();
        if (EntryAt(e.GetPosition(Root)) is { } entry)
        {
            // 選択済みの項目の上なら今の選択全体、そうでなければその項目だけを対象にする
            if (!FileList.SelectedItems.Contains(entry))
            {
                FileList.SelectedItems.Clear();
                FileList.SelectedItems.Add(entry);
            }
            paths.AddRange(FileList.SelectedItems.OfType<FileEntry>().Select(x => x.FullPath));
        }
        if (paths.Count == 0 && IsBookmarks(state.Path)) return;   // ブックマーク一覧の空き領域には、フォルダーのメニューが無い
        var extended = IsShiftDown();
        DispatcherQueue.TryEnqueue(() => _ = ShowShellMenuAsync(paths, state.Path, extended));
    }

    private void FolderTree_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var path = FolderAt(e.GetPosition(Root));
        if (path is null || IsVirtualView(path) || CurrentState is null) return;
        e.Handled = true;
        var extended = IsShiftDown();
        DispatcherQueue.TryEnqueue(() => _ = ShowShellMenuAsync([path], CurrentState.Path, extended, fromTree: true));
    }

    private const uint PasteCommandId = 0x8002; // ShellMenu の IdLast（0x7FFF）より大きい
    private const string PasteLabel = "貼り付け(&P)";

    /// <summary>空き領域のメニューで、クリップボードにコピー・切り取りしたファイルがあるとき。</summary>
    private static bool ShowsPasteItem(List<string> paths) => paths.Count == 0 && ClipboardFiles.HasFiles();

    private static bool IsShiftDown()
        => InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);

    /// <summary>座標の下にある一覧の行。</summary>
    private FileEntry? EntryAt(Point position)
    {
        foreach (var element in VisualTreeHelper.FindElementsInHostCoordinates(position, Root))
            for (DependencyObject? o = element; o is not null; o = VisualTreeHelper.GetParent(o))
                if (o is ListViewItem { Content: FileEntry entry })
                    return entry;
        return null;
    }

    /// <summary>paths が空ならフォルダーの空き領域のメニュー、あればその項目のメニューを出して、選ばれた操作を実行する。</summary>
    private async Task ShowShellMenuAsync(List<string> paths, string folder, bool extended, bool fromTree = false)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        using var menu = paths.Count > 0 ? ShellMenu.ForItems(paths, extended) : ShellMenu.ForBackground(folder, hwnd, extended);
        if (menu is null) return;

        // このアプリ独自の項目: ファイルの「貼り付け」。空き領域のシェルのメニューには入らない（エクスプローラーでは一覧の側が足している）
        if (ShowsPasteItem(paths)) menu.AddItem(PasteCommandId, PasteLabel, '\uE77F');

        // このアプリ独自の項目: クリップボードに画像があるときの保存（シェルの「貼り付け」は画像では使えない）
        var imageTarget = PasteImageTarget(paths, folder);
        if (imageTarget is not null) menu.AddItem(PasteImageCommandId, PasteImageLabel, '\uE77F'); // 貼り付け

        // このアプリ独自の項目: 選択した項目（なければ今のフォルダー）のサイズを計算してステータスバーに出す
        if (paths.All(p => Directory.Exists(p) || File.Exists(p))) // 機器などファイルでないものには出さない
            menu.AddItem(CalcSizeCommandId, "サイズを計算", '\uE8EF'); // 電卓

        GetCursorPos(out var pt);
        var id = menu.Show(hwnd, pt.X, pt.Y);
        if (id == 0) return;
        if (id == PasteCommandId)
        {
            await PasteAsync(folder);
            return;
        }
        if (id == PasteImageCommandId)
        {
            await PasteImageAsync(imageTarget!);
            return;
        }
        if (id == CalcSizeCommandId)
        {
            Track(CalculateSizeAsync(paths.Count > 0 ? paths : [folder]));
            return;
        }

        switch (menu.VerbOf(id))
        {
            case "rename" when paths.Count == 1 && fromTree:
                BeginTreeRename(FindTreeNode(paths[0]));
                return;
            case "rename" when paths.Count == 1:
                BeginRename((FileList.ItemsSource as IEnumerable<FileEntry>)?.FirstOrDefault(x => x.FullPath == paths[0]));
                return;
            case "open" when paths.Count == 1 && Directory.Exists(paths[0]):
                Navigate(paths[0]);
                return;
            // 削除と貼り付けはアプリ側で実行する（元に戻す履歴に積むため）
            case "delete" when paths.Count > 0:
                await DeleteAsync(paths);
                return;
            case "paste" when paths.Count == 0:
                await PasteAsync(folder);
                return;
            case "paste" when paths.Count == 1 && Directory.Exists(paths[0]):
                await PasteAsync(paths[0]);
                return;
        }

        if (paths.Count == 0 && menu.IsNewItemCommand(id))
        {
            await CreateNewItemAsync(() => menu.Invoke(id, hwnd, pt.X, pt.Y), folder);
            return;
        }

        menu.Invoke(id, hwnd, pt.X, pt.Y);
        await RefreshAfterShellAsync();
    }

    /// <summary>
    /// 「新規作成」を実行し、できた項目を選んで名前の変更状態にする（エクスプローラーと同じ）。
    /// ショートカット（.lnk）は作成の画面（ウィザード）が続くので、そのままにする。
    /// </summary>
    private async Task CreateNewItemAsync(Func<bool> invoke, string folder)
    {
        static HashSet<string> Names(string dir)
        {
            try { return new HashSet<string>(Directory.EnumerateFileSystemEntries(dir), StringComparer.OrdinalIgnoreCase); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        }

        var before = await Task.Run(() => Names(folder));
        invoke();

        string? created = null;
        for (var i = 0; i < 20 && created is null; i++) // できるのが少し遅れても拾えるように、約3秒まで待つ
        {
            if (i > 0) await Task.Delay(150);
            created = await Task.Run(() => Names(folder).FirstOrDefault(p => !before.Contains(p)));
        }
        if (created is null || created.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            await RefreshAfterShellAsync();
            return;
        }

        if (CurrentState is not { } state || state.Path != folder) return;
        state.PendingSelect = created; // 読み直し後は、元の位置ではなく新しい項目を表示する
        await RefreshAsync(keepView: true);
        if (CurrentState != state || state.Path != folder) return;
        var entry = (FileList.ItemsSource as IEnumerable<FileEntry>)?
            .FirstOrDefault(x => string.Equals(x.FullPath, created, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return; // 隠しファイル・検索結果の表示中など、一覧に出ないもの

        if (BeginRename(entry)) return;
        await Task.Delay(100); // 行がまだ作られていなければ、少し待ってもう一度
        BeginRename(entry);
    }

    /// <summary>
    /// シェルの操作の後に、フォルダーの中身が変わっていれば一覧を更新する。変わっていなければ何もしない
    /// （コピー・切り取りでは中身は変わらないので、スクロール位置や選択を乱さない）。
    /// 貼り付けや削除の完了が遅れる場合に備えて、少し置いてもう一度確かめる。
    /// </summary>
    private async Task RefreshAfterShellAsync()
    {
        await RefreshAsync(keepView: true, onlyIfChanged: true);
        await Task.Delay(1000);
        await RefreshAsync(keepView: true, onlyIfChanged: true);
    }

    /// <summary>一覧を読み直す（バックグラウンド）。スクロール位置と選択を保つ。onlyIfChanged なら、中身が同じときは何もしない。</summary>
    private void RefreshKeepingView(bool onlyIfChanged) => Track(RefreshAsync(keepView: true, onlyIfChanged));

    /// <summary>更新ボタン・F5・Ctrl+R: 選択とスクロール位置を保って読み直す。
    /// 読み込み中（一覧が空）の間は何もしない（空の一覧の「選択なし」を覚えて、選択を忘れないように）。</summary>
    private void ReloadByUser()
    {
        if (CurrentState is not { } state || (!IsPc(state.Path) && _listState is null)) return;
        RefreshKeepingView(onlyIfChanged: false);
    }

    private void RefreshButton_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => ReloadByUser();

    private async Task RefreshAndSelectAsync(string renamed, string? clicked, bool addRenamed)
    {
        await RefreshAsync(keepView: true);
        if (FileList.ItemsSource is not IEnumerable<FileEntry> entries) return;
        var entry = entries.FirstOrDefault(x => x.FullPath == (clicked ?? renamed));
        FileList.SelectedItem = entry;
        if (clicked is not null && addRenamed && entries.FirstOrDefault(x => x.FullPath == renamed) is { } other)
            FileList.SelectedItems.Add(other);
        if (entry is not null) FollowItem(entry); // 見えていれば動かない。フォーカスも行へ戻す
    }

    /// <summary>実際の名前変更。失敗したらステータスバーに出す。</summary>
    internal bool RenameTo(string path, string newName, string? clicked = null, bool addRenamed = false)
    {
        var dir = Path.GetDirectoryName(path.TrimEnd('\\', '/'));
        if (string.IsNullOrEmpty(newName) || dir is null || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            StatusText.Text = "名前に使えない文字が含まれています";
            return false;
        }
        var dest = Path.Combine(dir, newName);
        if (string.Equals(dest, path, StringComparison.Ordinal)) return false;
        if (File.Exists(dest) || Directory.Exists(dest))
        {
            StatusText.Text = $"同じ名前がすでにあります: {newName}";
            return false;
        }
        // 見張り（FileSystemWatcher）が中のフォルダーを掴んでいると、親フォルダーの名前を変えられない。先に外す
        // （変更後の Refresh → ApplyChrome で付け直す）
        var isDir = Directory.Exists(path);
        if (isDir && _watchedPath is { } watched && IsSameOrUnder(watched.TrimEnd('\\', '/'), path.TrimEnd('\\', '/'))) StopWatcher();
        try
        {
            if (isDir) Directory.Move(path, dest);
            else File.Move(path, dest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"名前を変更できません: {ex.Message}";
            if (CurrentState is { } cur) UpdateWatcher(cur.Path);
            return false;
        }

        BookmarkMoved(path, dest);
        RemapTabPaths(path, dest);
        TreeRenamed(path, dest);
        RecordUndo(new RenameAction(path, dest));
        Track(RefreshAndSelectAsync(dest, clicked, addRenamed));
        return true;
    }
}
