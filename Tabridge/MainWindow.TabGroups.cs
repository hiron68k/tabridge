using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;

namespace Tabridge;

// フォルダータブを別の作業グループへ移動・コピーする。タブの右クリックメニューか、下部のグループタブへのドラッグ（Ctrl＝コピー）。
public sealed partial class MainWindow
{
    private TabViewItem? _draggedFolderTab;                       // ドラッグ中のフォルダータブ
    private (TabViewItem Tab, TabViewItem Group, bool Copy)? _tabDrop; // ドロップ先。ドラッグが終わってから処理する

    private void InitTabGroups()
    {
        FolderTabs.TabDragStarting += (_, e) =>
        {
            _draggedFolderTab = e.Tab;
            _tabDrop = null;
            // 並べ替えが有効だと、重ねたグループタブが隙間を作って横へ逃げ、狙ったタブに落とせない
            GroupTabs.CanReorderTabs = false;
            e.Data.RequestedOperation = DataPackageOperation.Move | DataPackageOperation.Copy;
        };
        FolderTabs.TabDragCompleted += (_, _) =>
        {
            _draggedFolderTab = null;
            GroupTabs.CanReorderTabs = true;
            // ドラッグの途中でタブの一覧を変えないように、終わった後で移す
            if (_tabDrop is { } drop) DispatcherQueue.TryEnqueue(() => TransferTabToGroup(drop.Tab, drop.Group, drop.Copy));
            _tabDrop = null;
        };
        GroupTabs.AllowDrop = true;
        GroupTabs.TabStripDragOver += GroupTabs_TabStripDragOver;
        GroupTabs.TabStripDrop += GroupTabs_TabStripDrop;
    }

    /// <summary>ドラッグ中のフォルダータブを受け付けるグループ（今のグループは対象外）。</summary>
    private TabViewItem? TabDropGroup(DragEventArgs e)
    {
        if (_draggedFolderTab is null) return null;
        foreach (var element in ElementsUnder(e))
            for (var o = element; o is not null; o = VisualTreeHelper.GetParent(o))
                if (o is TabViewItem { Tag: WorkGroup } group)
                    return ReferenceEquals(group, GroupTabs.SelectedItem) ? null : group;
        return null;
    }

    private void GroupTabs_TabStripDragOver(object sender, DragEventArgs e)
    {
        if (_draggedFolderTab is null)
        {
            if (IsFileDrag(e)) GroupTabs_FileDragOver(e); // ファイルのドラッグ（DropTarget.cs）。グループタブの並べ替えはそのまま
            return;
        }
        if (TabDropGroup(e) is not { } group)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }
        var copy = e.Modifiers.HasFlag(DragDropModifiers.Control);
        e.AcceptedOperation = copy ? DataPackageOperation.Copy : DataPackageOperation.Move;
        e.DragUIOverride.Caption = $"「{GroupName(group)}」へ{(copy ? "コピー" : "移動")}";
        e.DragUIOverride.IsCaptionVisible = true;
        e.Handled = true;
    }

    private async void GroupTabs_TabStripDrop(object sender, DragEventArgs e)
    {
        if (_draggedFolderTab is null)
        {
            if (IsFileDrag(e)) await GroupTabs_FileDropAsync(e);
            return;
        }
        if (_draggedFolderTab is { } tab && TabDropGroup(e) is { } group)
            _tabDrop = (tab, group, e.Modifiers.HasFlag(DragDropModifiers.Control));
    }

    /// <summary>今のグループのタブを、別のグループの末尾へ移動（copy なら複製）する。表示中のグループは変えない。</summary>
    private bool TransferTabToGroup(TabViewItem tab, TabViewItem target, bool copy)
    {
        if (target.Tag is not WorkGroup group || ReferenceEquals(target, GroupTabs.SelectedItem) || !FolderTabs.TabItems.Contains(tab))
            return false;

        var state = (FolderTabState)tab.Tag;
        var name = FolderName(state.Path);
        TabViewItem moved;
        if (copy)
        {
            moved = CreateFolderTab(state.Path);
            var s = (FolderTabState)moved.Tag;
            s.ViewerMode = state.ViewerMode;
            s.NormalView = state.NormalView;
            s.ViewerView = state.ViewerView;
            s.ShownColumns = [.. state.ShownColumns];
            s.Sort = state.Sort;
            if (state.Pinned) SetPinned(moved, true);
        }
        else
        {
            moved = tab;
            FolderTabs.TabItems.Remove(tab);
            if (FolderTabs.TabItems.Count == 0) AddFolderTab(HomePath); // グループは常に1タブ以上
        }
        group.Tabs.Add(moved);
        group.Selected = moved; // そのグループを開いたときに、移したタブを表示する
        _ = ShowAfterLoadAsync($"タブ「{name}」を「{GroupName(target)}」へ{(copy ? "コピー" : "移動")}しました");
        ScheduleSave();
        return true;
    }

    // 表示中のタブを移すと次のタブの一覧を読み込むので、件数の表示に上書きされないよう、読み終えてから知らせる
    private async Task ShowAfterLoadAsync(string message)
    {
        StatusText.Text = message;
        if (_loadTask is { } load) await load;
        StatusText.Text = message;
    }

    /// <summary>右クリックメニューの「別の作業グループへ移動／コピー」の中身を作る。</summary>
    private void FillGroupMenu(MenuFlyoutSubItem menu, TabViewItem tab, bool copy)
    {
        menu.Items.Clear();
        foreach (var group in GroupTabs.TabItems.OfType<TabViewItem>())
        {
            if (ReferenceEquals(group, GroupTabs.SelectedItem)) continue;
            var target = group;
            var item = new MenuFlyoutItem { Text = GroupName(group) };
            item.Click += (_, _) => TransferTabToGroup(tab, target, copy);
            menu.Items.Add(item);
        }
        menu.IsEnabled = menu.Items.Count > 0;
    }

    /// <summary>テスト用: タブを別のグループへ移す。メニューの移動先の名前も返す。</summary>
    internal object TestTabToGroup(int tabIndex, int groupIndex, bool copy)
    {
        var tab = (TabViewItem)FolderTabs.TabItems[tabIndex];
        var menu = new MenuFlyoutSubItem();
        FillGroupMenu(menu, tab, copy);
        var names = menu.Items.OfType<MenuFlyoutItem>().Select(i => i.Text).ToArray();
        var done = TransferTabToGroup(tab, (TabViewItem)GroupTabs.TabItems[groupIndex], copy);
        return new { done, targets = names };
    }
}
