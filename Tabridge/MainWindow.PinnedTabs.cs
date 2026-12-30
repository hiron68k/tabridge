using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Tabridge;

// フォルダータブのピン留め: ダブルクリックか右クリックメニューでON/OFF。ピン留め中は閉じられず、フォルダー移動は新しいタブで開く（Navigate / CloseFolderTab）。
// 保存は GroupSettings.PinnedTabs。
public sealed partial class MainWindow
{
    private void InitPinnedTabs() => FolderTabs.DoubleTapped += FolderTabs_DoubleTapped;

    /// <summary>フォルダータブの右クリックメニュー（ピン留め／解除）。</summary>
    private void AttachTabMenu(TabViewItem tab)
    {
        var item = new MenuFlyoutItem();
        var menu = new MenuFlyout();
        menu.Items.Add(item);
        menu.Items.Add(new MenuFlyoutSeparator());
        var move = new MenuFlyoutSubItem { Text = "別の作業グループへ移動" };
        var copy = new MenuFlyoutSubItem { Text = "別の作業グループへコピー" };
        menu.Items.Add(move);
        menu.Items.Add(copy);
        menu.Opening += (_, _) =>
        {
            UpdateTabMenuItem(item, tab);
            FillGroupMenu(move, tab, copy: false);
            FillGroupMenu(copy, tab, copy: true);
        };
        item.Click += (_, _) => TogglePinned(tab);
        tab.ContextFlyout = menu;
    }

    private static void UpdateTabMenuItem(MenuFlyoutItem item, TabViewItem tab)
    {
        var pinned = ((FolderTabState)tab.Tag).Pinned;
        item.Text = pinned ? "ピン留めを外す" : "ピン留め";
        item.Icon = new SymbolIcon(pinned ? Symbol.UnPin : Symbol.Pin);
    }

    /// <summary>テスト用: 右クリックメニューの項目名を返し、invoke ならその項目を実行する。</summary>
    internal string? TestTabMenu(int index, bool invoke)
    {
        if (index < 0 || index >= FolderTabs.TabItems.Count) return null;
        var tab = (TabViewItem)FolderTabs.TabItems[index];
        if (tab.ContextFlyout is not MenuFlyout menu || menu.Items[0] is not MenuFlyoutItem item) return null;
        UpdateTabMenuItem(item, tab);
        var text = item.Text;
        if (invoke) TogglePinned(tab);
        return text;
    }

    /// <summary>フォルダータブのダブルクリックでピン留めのON/OFF。</summary>
    private void FolderTabs_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        foreach (var element in VisualTreeHelper.FindElementsInHostCoordinates(e.GetPosition(Root), Root))
            for (DependencyObject? o = element; o is not null; o = VisualTreeHelper.GetParent(o))
                if (o is TabViewItem { Tag: FolderTabState } tab && FolderTabs.TabItems.Contains(tab))
                {
                    e.Handled = true;
                    TogglePinned(tab);
                    return;
                }
    }

    private void TogglePinned(TabViewItem tab)
    {
        var pin = !((FolderTabState)tab.Tag).Pinned;
        SetPinned(tab, pin);
        StatusText.Text = pin ? "タブをピン留めしました" : "タブのピン留めを解除しました";
        ScheduleSave();
    }

    /// <summary>ピン留めの状態と見た目（ピンのアイコン、×ボタンなし）を合わせる。</summary>
    private static void SetPinned(TabViewItem tab, bool pinned)
    {
        ((FolderTabState)tab.Tag).Pinned = pinned;
        tab.IsClosable = !pinned;
        tab.IconSource = new SymbolIconSource { Symbol = pinned ? Symbol.Pin : Symbol.Folder };
    }
}
