using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Tabridge;

// 中クリック（フォルダーを新しいタブで開く）とマウスの戻る／進むボタン。
public sealed partial class MainWindow
{
    private void InitMouse()
    {
        // 一覧やツリーが先に処理してしまう（Handled になる）ことがあるので、処理済みでも受け取る
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Root_PointerPressed), true);
    }

    private void Root_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Root);
        var p = point.Properties;
        if (HandleMouseButton(p.IsMiddleButtonPressed, p.IsXButton1Pressed, p.IsXButton2Pressed, point.Position))
            e.Handled = true;
    }

    /// <summary>マウスのボタン操作を処理する。処理したら true。</summary>
    private bool HandleMouseButton(bool middle, bool xButton1, bool xButton2, Point position)
    {
        if (xButton1) { BackButton_Click(this, new RoutedEventArgs()); return true; }
        if (xButton2) { ForwardButton_Click(this, new RoutedEventArgs()); return true; }
        if (!middle) return false;

        // 検索結果の「場所」（薄い文字）の上なら、その場所を新しいタブで開き、その項目を選択状態にしておく
        if (LocationAt(position) is var (locFolder, locFile))
        {
            OpenInBackgroundTab(locFolder, locFile);
            return true;
        }

        var folder = FolderAt(position);
        if (folder is null) return false;
        OpenInBackgroundTab(folder);
        return true;
    }

    /// <summary>今のグループで path を開いているタブがあれば、そのタブへ切り替える（selectFile があれば選択する）。無ければ false。
    /// 検索結果を表示中のタブは、そのフォルダーを開いているとはみなさない。</summary>
    private bool SwitchToOpenTab(string path, string? selectFile)
    {
        bool Shows(object item) => item is TabViewItem { Tag: FolderTabState s }
            && string.IsNullOrEmpty(s.SearchText)
            && string.Equals(s.Path.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        var current = FolderTabs.SelectedItem;
        var tab = current is not null && Shows(current) ? current : FolderTabs.TabItems.FirstOrDefault(Shows);
        if (tab is not TabViewItem { Tag: FolderTabState state }) return false;
        if (selectFile is not null) state.PendingSelect = selectFile;
        if (!ReferenceEquals(tab, current)) FolderTabs.SelectedItem = tab; // SelectionChanged で表示される
        else if (selectFile is not null) Refresh();
        return true;
    }

    /// <summary>新しいタブでフォルダーを開く。今のタブは切り替えない（ブラウザーの中クリックと同じ）。
    /// 同じグループですでに開いていれば、新しく作らずそのタブへ切り替える（設定で、重複を許して常に新しいタブにもできる）。</summary>
    private void OpenInBackgroundTab(string path, string? selectFile = null)
    {
        if (!IsVirtualView(path) && !Directory.Exists(path))
        {
            StatusText.Text = $"フォルダーが見つかりません: {path}";
            return;
        }
        if (_noDuplicateTabs && SwitchToOpenTab(path, selectFile)) return;
        // 追加しただけでは選択が変わらないよう、末尾に足す（AddFolderTab は選択まで行う）
        var tab = CreateFolderTab(path);
        if (selectFile is not null && tab.Tag is FolderTabState state) state.PendingSelect = selectFile;
        FolderTabs.TabItems.Add(tab);
    }

    /// <summary>座標の下にある、一覧のフォルダー行またはツリーのノードのパス。</summary>
    private string? FolderAt(Point position)
    {
        foreach (var element in VisualTreeHelper.FindElementsInHostCoordinates(position, Root))
            for (DependencyObject? o = element; o is not null; o = VisualTreeHelper.GetParent(o))
            {
                if (o is ListViewItem { Content: FileEntry { IsDirectory: true } entry })
                    return entry.FullPath;
                if (o is GridViewItem { Content: DriveEntry { IsReady: true, IsShellItem: false } drive })
                    return drive.Path;
                if (o is TreeViewItem container && FolderTree.NodeFromContainer(container)?.Content is TreeItem item)
                    return item.Path;
            }
        return null;
    }
}
