using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Tabridge;

// フォルダーツリーの子フォルダーの増減を自動で反映する。
// FileSystemWatcher は使わず、約2秒ごとにフォルダーの更新日時を見て、変わったものだけ読み直す。
// （見張りのハンドルを持つと、その上のフォルダーの名前変更が「アクセスが拒否されました」になり、取り外しドライブも外せなくなるため）
public sealed partial class MainWindow
{
    private DispatcherQueueTimer? _treeTimer;
    private bool _treeChecking;
    private bool _treeRecheck; // 読み直している間に、次の読み直しを頼まれた

    private void InitTreeWatch()
    {
        _treeTimer = DispatcherQueue.CreateTimer();
        _treeTimer.Interval = TimeSpan.FromSeconds(2);
        _treeTimer.Tick += (_, _) => _ = CheckTreeAsync(force: false);
        _treeTimer.Start();
        Closed += (_, _) => _treeTimer.Stop();
        // 更新日時が変わらないファイルシステム（exFAT など）もあるので、ウィンドウへ戻ってきたときは中身を読んで比べる
        Activated += (_, e) => { if (e.WindowActivationState != WindowActivationState.Deactivated) _ = CheckTreeAsync(force: true); };
    }

    /// <summary>
    /// 読み直しの対象: 画面に出ている（親がすべて展開されている）ノードのうち、展開中のものと、子が無いもの（増えたら矢印を出す）。
    /// </summary>
    private void CollectWatchedNodes(IList<TreeViewNode> nodes, List<(TreeViewNode Node, string Path, DateTime? Stamp)> found)
    {
        foreach (var node in nodes)
        {
            if (node.Content is TreeItem item && !IsVirtualView(item.Path) && !node.HasUnrealizedChildren
                && (node.IsExpanded || node.Children.Count == 0))
                found.Add((node, item.Path, item.ChildStamp));
            if (node.IsExpanded) CollectWatchedNodes(node.Children, found);
        }
    }

    private async Task CheckTreeAsync(bool force)
    {
        if (_windowClosed) return;
        if (_treeChecking) { _treeRecheck |= force; return; }
        var targets = new List<(TreeViewNode Node, string Path, DateTime? Stamp)>();
        CollectWatchedNodes(FolderTree.RootNodes, targets);
        _treeChecking = true;
        try
        {
            var changed = await Task.Run(() =>
            {
                var result = new List<(TreeViewNode Node, string Path, DateTime Stamp, List<(string Name, string Path, bool Hidden)> Folders)>();
                foreach (var (node, path, stamp) in targets)
                {
                    var now = FolderStamp(path);
                    // ドライブ直下は項目が少ないので、更新日時に頼らず毎回読む
                    if (!force && now == stamp && Path.GetPathRoot(path) != path) continue;
                    if (SubFolders(path) is { } folders) result.Add((node, path, now, folders));
                }
                return result;
            });
            if (_windowClosed || _treeEditNode is not null) return; // 名前の編集中は、編集が終わってから（次の回で反映）
            foreach (var (node, path, stamp, folders) in changed)
                if (node.Content is TreeItem item && item.Path == path && !node.HasUnrealizedChildren)
                {
                    item.ChildStamp = stamp;
                    MergeChildren(node, folders);
                }
        }
        finally { _treeChecking = false; }
        if (_treeRecheck) { _treeRecheck = false; await CheckTreeAsync(force: true); }
    }

    /// <summary>このアプリがファイルを動かした直後: 次の回（2秒ごと）を待たずに、ツリーへ反映する。</summary>
    private void UpdateTreeNow() => _ = CheckTreeAsync(force: true);

    /// <summary>隠し項目の表示を切り替えたとき: 読み込み済みのノードをすべて読み直しの対象にする（閉じているノードは、開いたときに読む）。</summary>
    private void ReloadTree()
    {
        void Forget(IList<TreeViewNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (node.Content is TreeItem item) item.ChildStamp = null;
                Forget(node.Children);
            }
        }
        Forget(FolderTree.RootNodes);
        _ = CheckTreeAsync(force: true);
    }

    private static DateTime FolderStamp(string path)
    {
        try { return Directory.GetLastWriteTimeUtc(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return default; }
    }

    /// <summary>ツリーに出す子フォルダー（隠し項目は HiddenItems。名前順）。読めなければ null。</summary>
    private static List<(string Name, string Path, bool Hidden)>? SubFolders(string path)
    {
        try
        {
            return new DirectoryInfo(path).EnumerateDirectories()
                .Where(d => !HiddenItems.IsSkipped(d.Attributes))
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(d => (d.Name, d.FullName, (d.Attributes & FileAttributes.Hidden) != 0))
                .ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>今の子を、実際のフォルダーに合わせる。残るノードはそのまま（展開・選択を保つ）。</summary>
    private void MergeChildren(TreeViewNode node, List<(string Name, string Path, bool Hidden)> folders)
    {
        var wanted = folders.ToDictionary(f => f.Path, f => (f.Name, f.Hidden), StringComparer.OrdinalIgnoreCase);
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var wasEmpty = node.Children.Count == 0;
        for (var i = node.Children.Count - 1; i >= 0; i--)
        {
            if (node.Children[i].Content is not TreeItem child) continue;
            if (!wanted.TryGetValue(child.Path, out var found))
            {
                node.Children.RemoveAt(i);
                continue;
            }
            existing.Add(child.Path);
            var name = found.Name;
            child.IsHidden = found.Hidden; // 属性の変更
            if (child.Name != name) child.Rename(name, Path.Combine(Path.GetDirectoryName(child.Path) ?? "", name)); // 大文字小文字だけの変更
        }
        // 子が無かったノードに増えたときは、閉じた状態で矢印を出す
        if (wasEmpty && folders.Count > 0) node.IsExpanded = false;
        foreach (var (name, path, hidden) in folders)
        {
            if (existing.Contains(path)) continue;
            var index = 0;
            while (index < node.Children.Count && node.Children[index].Content is TreeItem other
                   && StringComparer.CurrentCultureIgnoreCase.Compare(other.Name, name) < 0)
                index++;
            node.Children.Insert(index, NewNode(name, path, hidden: hidden));
        }
    }

    /// <summary>作ってある子が古ければ、その場で読み直す（閉じていたノードを開くとき、移動先がまだツリーに無いとき）。</summary>
    private void SyncChildren(TreeViewNode node, bool force = false)
    {
        if (node.HasUnrealizedChildren || node.Content is not TreeItem item || IsVirtualView(item.Path)) return;
        var now = FolderStamp(item.Path);
        if (!force && now == item.ChildStamp) return;
        if (SubFolders(item.Path) is not { } folders) return;
        item.ChildStamp = now;
        MergeChildren(node, folders);
    }

    // ---- テストモード用 ----

    internal bool TestTreeExpand(string path)
    {
        if (FindTreeNode(path) is not { } node) return false;
        EnsureChildren(node);
        SyncChildren(node);
        node.IsExpanded = true;
        return true;
    }
}
