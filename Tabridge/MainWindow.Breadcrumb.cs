using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Tabridge;

/// <summary>アドレス欄のパンくず表示。「PC &gt; D: &gt; git &gt; x」の各部分を押すとそこへ移動、「&gt;」を押すとその下のフォルダーの一覧が出る。</summary>
public sealed partial class MainWindow
{
    private sealed record Crumb(string Text, string Path);

    private List<Crumb> _crumbs = new();

    /// <summary>パスをパンくずの部分に分ける（先頭は「PC」。ブックマークは単独）。</summary>
    internal static List<(string Text, string Path)> SplitCrumbs(string path)
    {
        var list = new List<(string, string)>();
        if (IsBookmarks(path)) { list.Add(("ブックマーク", BookmarksPath)); return list; }
        list.Add(("PC", PcPath));
        if (IsPc(path) || string.IsNullOrWhiteSpace(path)) return list;
        var root = System.IO.Path.GetPathRoot(path) ?? "";
        var current = root;
        if (root.Length > 0) list.Add((root.TrimEnd('\\'), root));
        var rest = path.Substring(root.Length).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in rest)
        {
            current = current.Length == 0 ? part : System.IO.Path.Combine(current, part);
            list.Add((FolderName(current), current));
        }
        return list;
    }

    private void BuildBreadcrumb(string path)
    {
        BreadcrumbPanel.Children.Clear();
        _crumbs = SplitCrumbs(path).Select(c => new Crumb(c.Text, c.Path)).ToList();
        var font = Root.Resources["AppFont"];
        for (var i = 0; i < _crumbs.Count; i++)
        {
            var crumb = _crumbs[i];
            var name = new Button
            {
                Content = crumb.Text, Tag = crumb.Path, Padding = new Thickness(6, 2, 6, 2), MinWidth = 0, MinHeight = 0,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            name.SetBinding(Control.FontSizeProperty, new Binding { Source = font, Path = new PropertyPath("Size") });
            name.Click += (_, _) => Navigate(crumb.Path);
            BreadcrumbPanel.Children.Add(name);

            if (IsBookmarks(crumb.Path)) continue; // ブックマークの下にフォルダーは無い
            var chevron = new Button
            {
                Content = "\uE76C", FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 10, Tag = crumb.Path,
                Padding = new Thickness(4, 6, 4, 6), MinWidth = 0, MinHeight = 0,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var next = i + 1 < _crumbs.Count ? _crumbs[i + 1].Path : null;
            chevron.Click += async (_, _) => await ShowChildMenuAsync(chevron, crumb.Path, next);
            BreadcrumbPanel.Children.Add(chevron);
        }
        // 長いときは末尾（今のフォルダー）が見えるようにする
        BreadcrumbPanel.LayoutUpdated -= ScrollBreadcrumbToEnd;
        BreadcrumbPanel.LayoutUpdated += ScrollBreadcrumbToEnd;
    }

    private void ScrollBreadcrumbToEnd(object? sender, object e)
    {
        BreadcrumbPanel.LayoutUpdated -= ScrollBreadcrumbToEnd;
        BreadcrumbScroller.ChangeView(BreadcrumbScroller.ScrollableWidth, null, null, true);
    }

    /// <summary>パスの直下のフォルダー（「PC」ならドライブ）の名前とパス。</summary>
    internal static List<(string Name, string Path)> ChildFolders(string path)
    {
        var list = new List<(string, string)>();
        try
        {
            if (IsPc(path))
            {
                foreach (var d in DriveInfo.GetDrives()) list.Add((d.Name.TrimEnd('\\'), d.Name));
                return list;
            }
            foreach (var dir in new DirectoryInfo(path).EnumerateDirectories())
            {
                if (HiddenItems.IsSkipped(dir.Attributes)) continue;
                list.Add((dir.Name, dir.FullName));
                if (list.Count >= 300) break;
            }
            list.Sort((a, b) => string.Compare(a.Item1, b.Item1, StringComparison.CurrentCultureIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return list;
    }

    private MenuFlyout? _crumbMenu;

    private async Task ShowChildMenuAsync(FrameworkElement anchor, string path, string? current)
    {
        var children = await Task.Run(() => ChildFolders(path));
        var menu = new MenuFlyout();
        if (children.Count == 0)
        {
            menu.Items.Add(new MenuFlyoutItem { Text = "（フォルダーなし）", IsEnabled = false });
        }
        foreach (var (name, childPath) in children)
        {
            var item = new MenuFlyoutItem { Text = name };
            if (current is not null && string.Equals(childPath.TrimEnd('\\'), current.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                item.FontWeight = FontWeights.Bold; // 今たどっているフォルダー
            var target = childPath;
            item.Click += (_, _) => Navigate(target);
            menu.Items.Add(item);
        }
        _crumbMenu = menu;
        menu.ShowAt(anchor);
    }

    // ---- テキスト入力への切り替え ----

    private bool _addressEditing;

    private void BeginAddressEdit()
    {
        _addressEditing = true;
        Breadcrumb.Visibility = Visibility.Collapsed;
        AddressBox.Visibility = Visibility.Visible;
        AddressBox.UpdateLayout();
        AddressBox.Focus(FocusState.Keyboard);
        AddressBox.SelectAll();
    }

    private void EndAddressEdit()
    {
        if (!_addressEditing) return;
        _addressEditing = false;
        if (CurrentState is { } state) AddressBox.Text = state.Path; // 入力途中の文字は捨てる
        AddressBox.Visibility = Visibility.Collapsed;
        Breadcrumb.Visibility = Visibility.Visible;
    }

    private void AddressBox_LostFocus(object sender, RoutedEventArgs e) => EndAddressEdit();

    /// <summary>パンくずの空き（ボタンの無い所）をクリックしたら、テキスト入力に切り替える。</summary>
    private void Breadcrumb_Tapped(object sender, TappedRoutedEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d is not null && !ReferenceEquals(d, Breadcrumb); d = VisualTreeHelper.GetParent(d))
            if (d is Button) return;
        BeginAddressEdit();
    }

    // ---- テストモード ----

    internal object TestBreadcrumbState() => new
    {
        editing = _addressEditing,
        breadcrumbVisible = Breadcrumb.Visibility == Visibility.Visible,
        addressVisible = AddressBox.Visibility == Visibility.Visible,
        crumbs = _crumbs.Select(c => c.Text).ToArray(),
        buttons = BreadcrumbPanel.Children.Count,
        scrollable = BreadcrumbScroller.ScrollableWidth,
        scrollOffset = BreadcrumbScroller.HorizontalOffset,
        width = Breadcrumb.ActualWidth,
        fontSize = (BreadcrumbPanel.Children.FirstOrDefault() as Control)?.FontSize,
    };

    /// <summary>番号（0 始まり）の部分を押したのと同じ。</summary>
    internal void TestCrumbClick(int index)
    {
        if (BreadcrumbPanel.Children.OfType<Button>().Where(b => b.FontFamily.Source != "Segoe Fluent Icons").ElementAtOrDefault(index) is { } b)
            Navigate((string)b.Tag);
    }

    /// <summary>番号の部分の後ろの「&gt;」を押したときに出る一覧（名前）。</summary>
    internal List<string> TestCrumbChildren(int index)
        => index >= 0 && index < _crumbs.Count ? ChildFolders(_crumbs[index].Path).Select(c => c.Name).ToList() : new();

    internal void TestCrumbEmptyClick() => BeginAddressEdit();
    internal void TestAddressCancel() => EndAddressEdit();
}
