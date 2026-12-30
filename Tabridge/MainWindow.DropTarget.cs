using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace Tabridge;

// ドロップ先の判定と強調表示、作業グループのタブへのドロップ。
// 強調は、行やタブの見た目を書き換えず、ウィンドウに重ねた1枚の枠（DropMark）を相手の位置へ動かして出す。
public sealed partial class MainWindow
{
    private FrameworkElement? _markedElement; // 強調している相手
    private Point _markedAt;                  // 強調を決めたときのポインターの位置

    private void InitDropMark()
    {
        // どの受け口も呼ばれない所（ステータスバーなど）へ移ったら消す。受け口は先に呼ばれ、位置を覚えているので、それ以外なら受け口の外
        Root.AddHandler(UIElement.DragOverEvent, new DragEventHandler((_, e) =>
        {
            if (e.GetPosition(Root) != _markedAt) ClearDropMark();
        }), true);
        Root.AddHandler(UIElement.DragLeaveEvent, new DragEventHandler((_, e) =>
        {
            // 子の間を移るたびに呼ばれるので、ウィンドウの外へ出たときだけ消す
            var p = e.GetPosition(Root);
            if (p.X <= 0 || p.Y <= 0 || p.X >= Root.ActualWidth - 1 || p.Y >= Root.ActualHeight - 1) ClearDropMark();
        }), true);
    }

    /// <summary>
    /// 指定の位置へ落としたときの行き先フォルダーと、強調する要素（ツリーの項目・タブ・フォルダーの行）。
    /// 一覧やプレビューは今のフォルダーで、強調はしない。
    /// </summary>
    private (string? Path, FrameworkElement? Element) DropTargetAt(Point position)
    {
        foreach (var element in VisualTreeHelper.FindElementsInHostCoordinates(position, Root))
            for (DependencyObject? o = element; o is not null; o = VisualTreeHelper.GetParent(o))
            {
                if (o is TreeViewItem node && FolderTree.NodeFromContainer(node)?.Content is TreeItem item) return (item.Path, node);
                if (o is TabViewItem { Tag: FolderTabState tab } folderTab) return (tab.Path, folderTab);
                if (o is TabViewItem { Tag: WorkGroup } group) return (GroupDropPath(group), group);
                if (o is ListViewItem { Content: FileEntry { IsDirectory: true } entry } row
                    && (_tileView || Root.TransformToVisual(FileList).TransformPoint(position).X <= ListRight)) return (entry.FullPath, row);
                if (o == FileList || o == PreviewPane) return (CurrentState?.Path, null);
            }
        return (null, null);
    }

    /// <summary>作業グループのタブへ落としたときの行き先（そのグループで選んでいるフォルダータブのフォルダー）。</summary>
    private string? GroupDropPath(TabViewItem group)
    {
        if (ReferenceEquals(group, GroupTabs.SelectedItem)) return CurrentState?.Path;
        if (group.Tag is not WorkGroup work) return null;
        return (work.Selected ?? work.Tabs.FirstOrDefault())?.Tag is FolderTabState state ? state.Path : null;
    }

    /// <summary>ドロップ先の枠を出す（<paramref name="target"/> が null なら消す）。</summary>
    private void MarkDrop(FrameworkElement? target, Point at)
    {
        _markedAt = at;
        _markedElement = target;
        if (target is null || target.ActualWidth <= 0)
        {
            DropMark.Visibility = Visibility.Collapsed;
            return;
        }
        // 上下を反転しているグループタブでも正しい位置になるよう、矩形ごと変換する
        var bounds = target.TransformToVisual(Root).TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
        Canvas.SetLeft(DropMark, bounds.X);
        Canvas.SetTop(DropMark, bounds.Y);
        DropMark.Width = bounds.Width;
        DropMark.Height = bounds.Height;
        DropMark.Visibility = Visibility.Visible;
    }

    private void ClearDropMark() => MarkDrop(null, default);

    // ---- 作業グループのタブ（ファイルのドラッグ） ----

    private void GroupTabs_FileDragOver(DragEventArgs e)
    {
        LockTabReorderForExternalDrag();
        ReapplyLockedTabWidths();
        var position = e.GetPosition(Root);
        var (dest, element) = DropTargetAt(position);
        if (element is not TabViewItem { Tag: WorkGroup } group)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            StopTabHover();
            ClearDropMark();
        }
        else
        {
            AcceptDrag(e, dest);
            if (e.AcceptedOperation != DataPackageOperation.None)
                e.DragUIOverride.Caption = $"「{GroupName(group)}」の{e.DragUIOverride.Caption}";
            TrackTabHover(e);
        }
        e.Handled = true;
    }

    private async Task GroupTabs_FileDropAsync(DragEventArgs e)
    {
        StopTabHover();
        ClearDropMark();
        var (dest, element) = DropTargetAt(e.GetPosition(Root));
        UnlockTabReorderAfterExternalDrag();
        if (element is TabViewItem { Tag: WorkGroup }) await DropAsync(e, dest);
    }

    // ---- テストモード用 ----

    /// <summary>
    /// 一覧の行（row）・ツリーの項目（tree、パス）・フォルダータブ（tab、番号）・グループタブ（group、番号）の中央へ
    /// 落とすとしたときの行き先を調べ、枠を出す。kind が none なら枠を消す。
    /// </summary>
    internal object TestDropOver(string kind, string key)
    {
        FrameworkElement? element = kind switch
        {
            "row" => (FileList.ItemsSource as IEnumerable<FileEntry>)?.FirstOrDefault(x => x.Name == key) is { } entry
                ? FileList.ContainerFromItem(entry) as FrameworkElement : null,
            "tree" => FindTreeNode(key) is { } node ? FolderTree.ContainerFromNode(node) as FrameworkElement : null,
            "tab" => FolderTabs.TabItems.ElementAtOrDefault(int.Parse(key)) as FrameworkElement,
            "group" => GroupTabs.TabItems.ElementAtOrDefault(int.Parse(key)) as FrameworkElement,
            _ => null,
        };
        if (element is null) { ClearDropMark(); return new { found = false }; }
        var bounds = element.TransformToVisual(Root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        // 詳細表示の行は右が一覧の外へ出ることがあるので、左寄りを調べる
        var point = new Point(bounds.X + Math.Min(bounds.Width / 2, 40), bounds.Y + bounds.Height / 2);
        var (path, target) = DropTargetAt(point);
        MarkDrop(target, point);
        return new
        {
            found = true,
            dest = path,
            marked = target is not null,
            matches = ReferenceEquals(target, element),
            rect = target is null ? null : new { x = Canvas.GetLeft(DropMark), y = Canvas.GetTop(DropMark), w = DropMark.Width, h = DropMark.Height },
        };
    }
}
