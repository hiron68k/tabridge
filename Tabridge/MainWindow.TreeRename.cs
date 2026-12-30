using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Tabridge;

// フォルダツリーでの名前の変更: 右クリックの「名前の変更」か、ツリーにフォーカスがあるときの F2 で、ノードの名前をその場で編集する。
// Enter／フォーカス外れ＝確定（実処理は一覧と共通の RenameTo）、Esc＝取り消し。
public sealed partial class MainWindow
{
    private TreeViewNode? _treeEditNode;
    private TextBox? _treeEditBox;

    private static bool SamePath(string? a, string? b)
        => string.Equals(a?.TrimEnd('\\', '/'), b?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>パスに対応するツリーのノード（作ってある範囲だけ探す）。</summary>
    private TreeViewNode? FindTreeNode(string path)
    {
        TreeViewNode? Search(IEnumerable<TreeViewNode> nodes)
        {
            foreach (var n in nodes)
            {
                if (n.Content is TreeItem item && !IsVirtualView(item.Path) && SamePath(item.Path, path)) return n;
                if (n.Children.Count > 0 && Search(n.Children) is { } found) return found;
            }
            return null;
        }
        return Search(FolderTree.RootNodes);
    }

    /// <summary>ノードの名前を編集状態にする。ルート（クイックアクセス・ドライブ）と仮想の項目は対象外。</summary>
    internal bool BeginTreeRename(TreeViewNode? node)
    {
        if (node?.Content is not TreeItem item) return false;
        if (IsVirtualView(item.Path) || node.Depth == 0 || ReferenceEquals(node.Parent, _pcNode))
        {
            StatusText.Text = "この項目の名前はここでは変更できません";
            return false;
        }
        EndTreeRename(commit: true);
        EndRename(commit: true);

        BringTreeNodeIntoView(node, 3);
        FolderTree.UpdateLayout();
        if (FolderTree.ContainerFromNode(node) is not TreeViewItem container) return false;

        item.IsEditing = true;
        var box = FindNamed<TextBox>(container, "TreeEdit");
        if (box is null) { item.IsEditing = false; return false; }

        box.Text = item.Name;
        box.KeyDown += TreeEdit_KeyDown;
        box.LostFocus += TreeEdit_LostFocus;
        _treeEditNode = node;
        _treeEditBox = box;

        // 編集欄をツリーの幅に収める（長い名前でも、見えない所へカーソルが行かないように）
        box.Width = double.NaN;
        box.UpdateLayout();
        FitTreeEditBox(box);
        box.Focus(FocusState.Programmatic);
        box.SelectAll();
        return true;
    }

    /// <summary>編集欄の右端がツリーの表示幅（スクロールバー分を除く）を超えないよう、幅を決める。</summary>
    private void FitTreeEditBox(TextBox box)
    {
        var scroller = FindDescendant<ScrollViewer>(FolderTree);
        var viewport = scroller is { ViewportWidth: > 0 } ? scroller.ViewportWidth : FolderTree.ActualWidth;
        var left = box.TransformToVisual(FolderTree).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
        var width = Math.Max(60, viewport - left - 12);
        box.MinWidth = Math.Min(box.MinWidth, width);
        box.MaxWidth = width;
        box.Width = width;
    }

    private void TreeEdit_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) { e.Handled = true; EndTreeRename(commit: true); }
        else if (e.Key == VirtualKey.Escape) { e.Handled = true; EndTreeRename(commit: false); }
    }

    private void TreeEdit_LostFocus(object sender, RoutedEventArgs e) => EndTreeRename(commit: true);

    internal void EndTreeRename(bool commit)
    {
        var node = _treeEditNode;
        var box = _treeEditBox;
        if (node?.Content is not TreeItem item || box is null) return;

        // 先に状態を空にして、フォーカス移動による LostFocus からの再入を防ぐ
        _treeEditNode = null;
        _treeEditBox = null;
        box.KeyDown -= TreeEdit_KeyDown;
        box.LostFocus -= TreeEdit_LostFocus;

        var text = box.Text.Trim();
        item.IsEditing = false;
        if (commit && text.Length > 0 && text != item.Name) RenameTo(item.Path, text); // 成功すると TreeRenamed でノードも付け替わる
        else FolderTree.Focus(FocusState.Programmatic);
    }

    /// <summary>フォルダーの名前が変わったとき、ツリーのノードと、その中を表示しているタブのパスを付け替える。</summary>
    private void TreeRenamed(string oldPath, string newPath)
    {
        if (!Directory.Exists(newPath) || FindTreeNode(oldPath) is not { Content: TreeItem item } node) return;
        item.Rename(Path.GetFileName(newPath.TrimEnd('\\', '/')), newPath);
        // 子のパスも変わるので、作り直す（開いたときに読み直す）
        node.Children.Clear();
        node.IsExpanded = false;
        node.HasUnrealizedChildren = true;
        _ = item.LoadIconAsync();
    }

    /// <summary>名前が変わったフォルダーを開いているタブ（作業グループ内のものも）のパスを付け替える。</summary>
    private void RemapTabPaths(string oldPath, string newPath)
    {
        if (!Directory.Exists(newPath)) return;
        var tabs = FolderTabs.TabItems.OfType<TabViewItem>()
            .Concat(GroupTabs.TabItems.OfType<TabViewItem>().SelectMany(g => (g.Tag as WorkGroup)?.Tabs ?? new List<TabViewItem>()));
        foreach (var tab in tabs)
        {
            if (tab.Tag is not FolderTabState state || !IsSameOrUnder(state.Path.TrimEnd('\\', '/'), oldPath.TrimEnd('\\', '/'))) continue;
            state.Path = newPath.TrimEnd('\\', '/') + state.Path.TrimEnd('\\', '/').Substring(oldPath.TrimEnd('\\', '/').Length);
            if (ReferenceEquals(tab, FolderTabs.SelectedItem)) { tab.Header = FolderName(state.Path); }
        }
    }

    /// <summary>移動したフォルダーの中を開いているタブ（他の作業グループのものも）を、移動先へ付け替える。</summary>
    private void FollowMovedFolders(IEnumerable<(string From, string To)> moves)
    {
        foreach (var (from, to) in moves)
            if (Directory.Exists(to) && !Directory.Exists(from)) RemapTabPaths(from, to);
    }

    // ---- テストモード用 ----

    internal string? TestTreeEditing => (_treeEditNode?.Content as TreeItem)?.Name;
    internal string? TestTreeEditText => _treeEditBox?.Text;
    internal object? TestTreeEditGeometry => _treeEditBox is null ? null : new
    {
        left = _treeEditBox.TransformToVisual(FolderTree).TransformPoint(new Windows.Foundation.Point(0, 0)).X,
        width = _treeEditBox.ActualWidth,
        treeWidth = FolderTree.ActualWidth,
        viewport = FindDescendant<ScrollViewer>(FolderTree)?.ViewportWidth,
    };
    /// <summary>テスト用: ノードを折りたたむ（親を折りたたんだときの選択の確認）。</summary>
    internal bool TestTreeCollapse(string path)
    {
        if (FindTreeNode(path) is not { } node) return false;
        node.IsExpanded = false;
        return true;
    }

    internal bool TestBeginTreeRename(string path) => BeginTreeRename(FindTreeNode(path));
    internal void TestTreeEditSetText(string text) { if (_treeEditBox is not null) _treeEditBox.Text = text; }
    internal List<string> TestTreeNames(string path)
        => FindTreeNode(path)?.Children.Select(c => (c.Content as TreeItem)?.Name ?? "").ToList() ?? new();
}
