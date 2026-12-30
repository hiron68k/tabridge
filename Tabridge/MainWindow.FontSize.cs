using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Tabridge;

// 文字の大きさを3段階（小・中・大）で切り替える。Ctrl+= / Ctrl+- / Ctrl+0（中に戻す）、Ctrl+ホイール、ステータスバー右の選択ボックス（FontSizeBox）。設定に保存する。
// Grid などの Panel は FontSize を持たず継承されないので、主要なコントロールごとに設定する（中のテンプレートは継承する）。
public sealed partial class MainWindow
{
    private static readonly double[] FontSizes = { 12, 14, 18 };
    private static readonly string[] FontNames = { "小", "中", "大" };
    private int _fontLevel = 1;

    private void InitFontSize()
    {
        _fontLevel = Math.Clamp(_settings.FontLevel, 0, FontSizes.Length - 1);
        ApplyFontSize();
    }

    internal void ChangeFontLevel(int step) => SetFontLevel(_fontLevel + step);

    internal void SetFontLevel(int level)
    {
        level = Math.Clamp(level, 0, FontSizes.Length - 1);
        if (level == _fontLevel) return;
        _fontLevel = level;
        ApplyFontSize();
        ScheduleSave();
        StatusText.Text = $"文字の大きさ: {FontNames[level]}";
    }

    private void FontSizeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FontSizeBox.SelectedIndex >= 0) SetFontLevel(FontSizeBox.SelectedIndex);
    }

    private void ApplyFontSize()
    {
        if (FontSizeBox.SelectedIndex != _fontLevel) FontSizeBox.SelectedIndex = _fontLevel; // キー・ホイールの変更を反映（同じ値なら SetFontLevel は何もしない）
        var size = FontSizes[_fontLevel];
        ((AppFont)Root.Resources["AppFont"]).Size = size; // 一覧・ツリーの項目
        if (_tileView) ScheduleTileHeight();
        foreach (var c in new Control[] { FolderTabs, GroupTabs, AddressBox, SearchBox, FolderTree, FileList, PcView, PreviewToggle, FontSizeBox, ViewBtn0, ViewBtn1, ViewBtn2 })
            c.FontSize = size;
        foreach (var t in new[] { StatusText, HeaderNameText }.Concat(_headerTexts.Values))
            t.FontSize = size;
        _tabFontSize = size;
        foreach (var tab in FolderTabs.TabItems.Concat(GroupTabs.TabItems).OfType<TabViewItem>()) ApplyTabFont(tab);
    }

    // タブの見出しは TabViewItem のテンプレート内の ContentPresenter が固定の大きさを持つので、TabView.FontSize では変わらない。
    // 見出しの ContentPresenter へ直接設定する（テンプレート適用後＝Loaded 時と、大きさを変えたとき）。
    private static double _tabFontSize = 14;

    private static void ApplyTabFont(TabViewItem tab)
    {
        if (FindHeaderPresenter(tab) is { } p) p.FontSize = _tabFontSize;
    }

    private static ContentPresenter? FindHeaderPresenter(DependencyObject root)
    {
        for (int i = 0, n = VisualTreeHelper.GetChildrenCount(root); i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is ContentPresenter { Name: "ContentPresenter" } p) return p;
            if (FindHeaderPresenter(c) is { } r) return r;
        }
        return null;
    }

    /// <summary>新しく作ったタブに、文字の大きさを追従させる。</summary>
    private static void FollowFontSize(TabViewItem tab)
    {
        tab.Loaded += (_, _) => ApplyTabFont(tab);
    }

    // ---- テストモード用 ----

    /// <summary>選択ボックスで選んだことにする（SelectionChanged を通る）。</summary>
    internal void TestFontBox(int index) => FontSizeBox.SelectedIndex = Math.Clamp(index, 0, 2);

    internal object TestFontState() => new { level = _fontLevel, box = FontSizeBox.SelectedIndex, size = FontSizes[_fontLevel], list = FileList.FontSize, tree = FolderTree.FontSize, rowHeight = (FileList.ContainerFromIndex(0) as ListViewItem)?.ActualHeight, treeRowHeight = (FolderTree.RootNodes.Count > 0 ? FolderTree.ContainerFromNode(FolderTree.RootNodes[0]) as TreeViewItem : null)?.ActualHeight, pcTile = (PcDrives.ContainerFromIndex(0) as GridViewItem)?.ActualHeight, folderTab = FolderTabs.TabItems.OfType<TabViewItem>().Select(t => FindHeaderPresenter(t)?.FontSize).ToArray(), groupTab = GroupTabs.TabItems.OfType<TabViewItem>().Select(t => FindHeaderPresenter(t)?.FontSize).ToArray() };
}
