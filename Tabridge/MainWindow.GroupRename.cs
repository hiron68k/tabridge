using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Tabridge;

// 作業グループ名の変更: グループのタブをダブルクリック、右クリックの「名前の変更」、F2 で、タブの名前をその場で編集する。
// Enter かフォーカス外れで確定、Esc で取り消し。空にした場合は元の名前のまま。名前は設定ファイルに保存される。
public sealed partial class MainWindow
{
    private TabViewItem? _renamingGroup;
    private TextBox? _groupBox;
    private string? _groupOriginalName;

    private void InitGroupRename()
    {
        GroupTabs.DoubleTapped += GroupTabs_DoubleTapped;
        GroupTabs.RightTapped += GroupTabs_RightTapped;
    }

    /// <summary>グループの名前（編集中でも元の名前を返す）。</summary>
    private string GroupName(TabViewItem item)
        => item.Header as string ?? (ReferenceEquals(item, _renamingGroup) ? _groupOriginalName : null) ?? "";

    private TabViewItem? GroupTabAt(Windows.Foundation.Point position)
    {
        foreach (var element in VisualTreeHelper.FindElementsInHostCoordinates(position, Root))
            for (DependencyObject? o = element; o is not null; o = VisualTreeHelper.GetParent(o))
                if (o is TabViewItem { Tag: WorkGroup } tab)
                    return tab;
        return null;
    }

    private void GroupTabs_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_renamingGroup is not null) return;
        if (GroupTabAt(e.GetPosition(Root)) is { } tab)
        {
            e.Handled = true;
            BeginGroupRename(tab);
        }
    }

    private void GroupTabs_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (GroupTabAt(e.GetPosition(Root)) is not { } tab) return;
        e.Handled = true;

        var rename = new MenuFlyoutItem { Text = "名前の変更", Icon = new SymbolIcon(Symbol.Rename) };
        rename.Click += (_, _) => BeginGroupRename(tab);
        var close = new MenuFlyoutItem { Text = "閉じる", Icon = new SymbolIcon(Symbol.Cancel), IsEnabled = GroupTabs.TabItems.Count > 1 };
        close.Click += (_, _) => Track(CloseGroupWithConfirmAsync(tab)); // 右クリックしたタブを閉じる（選択中とは限らない）
        var flyout = new MenuFlyout();
        flyout.Items.Add(rename);
        flyout.Items.Add(BuildGroupColorMenu(tab));
        flyout.Items.Add(BuildGroupIconMenu(tab));
        flyout.Items.Add(close);
        flyout.ShowAt(tab, e.GetPosition(tab));
    }

    /// <summary>グループのタブの名前を編集状態にする。</summary>
    internal bool BeginGroupRename(TabViewItem? tab)
    {
        if (tab is null || tab.Tag is not WorkGroup) return false;
        EndGroupRename(commit: true);

        _groupOriginalName = tab.Header as string ?? "";
        var box = new TextBox
        {
            Text = _groupOriginalName,
            MinWidth = 100,
            MinHeight = 0,
            Height = 24,
            Padding = new Thickness(4, 0, 4, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        box.KeyDown += GroupBox_KeyDown;
        box.LostFocus += GroupBox_LostFocus;
        _renamingGroup = tab;
        _groupBox = box;
        GroupTabs.CanReorderTabs = false; // 文字を選ぶドラッグがタブの並べ替えにならないように
        tab.Header = box;

        box.UpdateLayout();
        box.Focus(FocusState.Programmatic);
        box.SelectAll();
        return true;
    }

    private void GroupBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) { e.Handled = true; EndGroupRename(commit: true); }
        else if (e.Key == VirtualKey.Escape) { e.Handled = true; EndGroupRename(commit: false); }
    }

    private void GroupBox_LostFocus(object sender, RoutedEventArgs e) => EndGroupRename(commit: true);

    internal void EndGroupRename(bool commit)
    {
        var tab = _renamingGroup;
        var box = _groupBox;
        if (tab is null || box is null) return;

        // 先に状態を空にして、フォーカス移動による LostFocus からの再入を防ぐ
        _renamingGroup = null;
        _groupBox = null;
        box.KeyDown -= GroupBox_KeyDown;
        box.LostFocus -= GroupBox_LostFocus;

        var text = box.Text.Trim();
        var original = _groupOriginalName ?? "";
        _groupOriginalName = null;
        tab.Header = commit && text.Length > 0 ? text : original;
        GroupTabs.CanReorderTabs = true;
        UpdateGroupTitle();
        if (commit && text.Length > 0 && text != original) ScheduleSave();
    }

    // ---- テストモード用 ----

    internal string? TestGroupEditing => _renamingGroup is null ? null : _groupOriginalName;
    internal string? TestGroupEditText => _groupBox?.Text;

    /// <summary>index 番目のグループの名前の編集を始める（name があれば入力し、commit なら確定、でなければ編集中のままにする）。</summary>
    internal bool TestGroupRename(int index, string? name, bool commit)
    {
        if (GroupTabs.TabItems.ElementAtOrDefault(index) is not TabViewItem tab) return false;
        if (!BeginGroupRename(tab)) return false;
        if (name is not null && _groupBox is not null) _groupBox.Text = name;
        if (commit) EndGroupRename(commit: true);
        return true;
    }

    internal void TestGroupEditCancel() => EndGroupRename(commit: false);
}
