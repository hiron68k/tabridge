using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Tabridge;

// テストモード（TestHost）から呼ばれる操作。実際のマウス・キーボード操作の代わりに、
// 同じ処理を直接呼ぶ。通常の起動では使われない。
public sealed partial class MainWindow
{
    internal object TestSnapshot()
    {
        var activeGroup = GroupTabs.SelectedItem as TabViewItem;
        return new
        {
            title = Title,
            version = AppInfo.Version,
            groups = GroupTabs.TabItems.OfType<TabViewItem>()
                .Select(g => new { name = g.Header as string, selected = ReferenceEquals(g, activeGroup) }).ToList(),
            tabs = FolderTabs.TabItems.OfType<TabViewItem>()
                .Select(t => new
                {
                    path = (t.Tag as FolderTabState)?.Path,
                    pinned = (t.Tag as FolderTabState)?.Pinned,
                    closable = t.IsClosable,
                    width = t.ActualWidth,
                    selected = ReferenceEquals(t, FolderTabs.SelectedItem),
                }).ToList(),
            tabDrag = TestTabDragState(),
            breadcrumb = TestBreadcrumbState(),
            captionRects = _captionRects?.Select(r => new { r.X, r.Y, r.Width, r.Height }).ToArray(),
            bookmarks = TestBookmarkState(),
            font = TestFontState(),
            previewView = TestPreviewState(),
            viewer = TestViewerState(),
            band = TestBandState(),
            path = CurrentState?.Path,
            address = AddressBox.Text,
            status = StatusText.Text,
            canBack = BackButton.IsEnabled,
            canForward = ForwardButton.IsEnabled,
            canUp = UpButton.IsEnabled,
            previewVisible = PreviewPane.Visibility == Visibility.Visible,
            preview = new
            {
                path = _previewPath,
                image = PreviewImage.Visibility == Visibility.Visible,
                video = PreviewVideo.Visibility == Visibility.Visible,
                message = PreviewMessage.Visibility == Visibility.Visible ? PreviewMessage.Text : null,
            },
            selected = (FileList.SelectedItem as FileEntry)?.Name,
            focus = new { type = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot)?.GetType().Name, inList = FocusIsIn(FileList) },
            selectedCount = FileList.SelectedItems.Count,
            scrollOffset = FindDescendant<ScrollViewer>(FileList)?.VerticalOffset,
            entries = (FileList.ItemsSource as IEnumerable<FileEntry>)?.Take(500)
                .Select(e => new { name = e.Name, isDirectory = e.IsDirectory, hasIcon = e.Icon is not null, size = e.SizeText, modified = e.Modified.ToString("O"), cut = e.IsCut, hidden = e.IsHidden }).ToList(),
            folderSizes = CurrentState?.FolderSizes.Select(kv => $"{kv.Key}={kv.Value.Size}@{kv.Value.Modified:O}").ToList(),
            sort = TestSortState(),
            search = _searchText,
            history = TestUndoState(),
            groupLook = TestGroupLookState(),
            treeEditing = TestTreeEditing,
            treeEditText = TestTreeEditText,
            treeEditBox = TestTreeEditGeometry,
            groupTitle = new { text = GroupTitle.Text, icon = GroupTitleIcon.Glyph, width = TitleDragLeft.ActualWidth },
            groupClosable = GroupTabs.TabItems.OfType<TabViewItem>().Select(t => t.IsClosable).ToList(),
            confirmOpen = TestConfirmOpen,
            settings = TestSettingsState(),
            groupEditing = TestGroupEditing,
            groupEditText = TestGroupEditText,
            watching = TestWatchedPath,
            pc = TestPcSnapshot(),
            editing = TestEditingName,
            editText = TestEditText,
            renamePending = TestIsRenamePending,
            treeSelected =(FolderTree.SelectedNode?.Content as TreeItem)?.Path,
            treeRoots = FolderTree.RootNodes.Select(n => (n.Content as TreeItem)?.Name).ToList(),
            window = new
            {
                x = AppWindow.Position.X,
                y = AppWindow.Position.Y,
                width = AppWindow.Size.Width,
                height = AppWindow.Size.Height,
            },
        };
    }

    internal void TestNavigate(string path) => Navigate(path);
    internal void TestAddressGo(string text) => GoToTyped(text);
    internal void TestBack() => BackButton_Click(this, new RoutedEventArgs());
    internal void TestForward() => ForwardButton_Click(this, new RoutedEventArgs());
    internal void TestUp() => UpButton_Click(this, new RoutedEventArgs());
    internal void TestNewTab(string? path) => AddFolderTab(string.IsNullOrEmpty(path) ? HomePath : path);

    /// <summary>
    /// 名前で指定した一覧の行（なければツリーの根のノード名）の位置でマウス操作を再現する。
    /// button: middle / back / forward。実際の当たり判定（座標からの検索）を通る。
    /// </summary>
    internal bool TestMouse(string button, string? name)
    {
        var point = new Windows.Foundation.Point(0, 0);
        if (name is not null)
        {
            FrameworkElement? target = null;
            if (FileList.ItemsSource is IEnumerable<FileEntry> entries)
                target = FileList.ContainerFromItem(entries.FirstOrDefault(e => e.Name == name)) as FrameworkElement;
            target ??= FolderTree.RootNodes.Where(n => (n.Content as TreeItem)?.Name == name)
                .Select(n => FolderTree.ContainerFromNode(n) as FrameworkElement).FirstOrDefault();
            if (target is null) return false;
            point = target.TransformToVisual(Root).TransformPoint(
                new Windows.Foundation.Point(target.ActualWidth / 2, target.ActualHeight / 2));
        }
        return HandleMouseButton(button == "middle", button == "back", button == "forward", point);
    }

    /// <summary>右クリックメニューの最上段の項目名（表示はしない）。paths が空なら空き領域のメニュー。</summary>
    internal List<string> TestContextItems(List<string> paths, string? folder)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        using var menu = paths.Count > 0 ? ShellMenu.ForItems(paths, false) : ShellMenu.ForBackground(folder ?? CurrentState!.Path, hwnd, false);
        // 実際のメニューと同じ独自項目
        if (ShowsPasteItem(paths)) menu?.AddItem(PasteCommandId, PasteLabel);
        if (PasteImageTarget(paths, folder ?? CurrentState!.Path) is not null) menu?.AddItem(PasteImageCommandId, PasteImageLabel);
        if (paths.All(p => Directory.Exists(p) || File.Exists(p))) menu?.AddItem(CalcSizeCommandId, "サイズを計算");
        return menu?.TopLevelLabels() ?? [];
    }

    /// <summary>右クリックメニューの動詞（copy / paste など）を表示せずに実行する。</summary>
    internal async Task<bool> TestContextInvoke(string verb, List<string> paths, string? folder)
    {
        // 削除と貼り付けは、実際のメニューと同じくアプリ側で実行する
        if (verb == "delete" && paths.Count > 0) return await DeleteAsync(paths);
        if (verb == "paste") return await PasteAsync(paths.Count == 1 && Directory.Exists(paths[0]) ? paths[0] : folder ?? CurrentState!.Path);

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        using var menu = paths.Count > 0 ? ShellMenu.ForItems(paths, false) : ShellMenu.ForBackground(folder ?? CurrentState!.Path, hwnd, false);
        var ok = menu?.InvokeVerb(verb, hwnd) ?? false;
        await RefreshAfterShellAsync();
        return ok;
    }

    /// <summary>ウィンドウ内の座標で、一番上に当たる部品（スクロールバー／境界線のつまみ／その他）を返す。</summary>
    internal string TestHit(double x, double y)
    {
        foreach (var element in Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(new Windows.Foundation.Point(x, y), Root))
            for (Microsoft.UI.Xaml.DependencyObject? o = element; o is not null; o = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(o))
            {
                if (o is Microsoft.UI.Xaml.Controls.Primitives.ScrollBar) return "scrollbar";
                if (o is ColumnResizer) return "resizer";
            }
        return "other";
    }

    /// <summary>空き領域のメニューの「新規作成」を表示せずに実行する（実際のメニューと同じ処理）。name は動詞か項目名。</summary>
    internal async Task<bool> TestContextNew(string name)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var folder = CurrentState!.Path;
        using var menu = ShellMenu.ForBackground(folder, hwnd, false);
        if (menu is null) return false;
        menu.PopulateSubmenus();
        var id = menu.FindNewItem(name);
        if (id == 0 || !menu.IsNewItemCommand(id)) return false;
        await CreateNewItemAsync(() => menu.Invoke(id, hwnd, 0, 0), folder);
        return true;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    /// <summary>
    /// 右クリックメニューを実際に表示し、指定ミリ秒後に自動で閉じる（描画や終了処理の確認用）。
    /// 前面化はしない。ウィンドウ内の (x, y)（物理ピクセル）に出す。メニューを閉じたら 0 を返す。
    /// </summary>
    internal async Task<uint> TestContextPopupAsync(List<string> paths, int x, int y, int closeAfterMs)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        using var menu = paths.Count > 0 ? ShellMenu.ForItems(paths, false) : ShellMenu.ForBackground(CurrentState!.Path, hwnd, false);
        if (menu is null) return 0;
        menu.AddItem(CalcSizeCommandId, "サイズを計算", '\uE8EF'); // 実際のメニューと同じ独自項目
        _ = Task.Delay(closeAfterMs).ContinueWith(_ => PostMessage(hwnd, 0x1F /* WM_CANCELMODE */, IntPtr.Zero, IntPtr.Zero));
        await Task.Yield();
        return menu.Show(hwnd, AppWindow.Position.X + x, AppWindow.Position.Y + y, activate: false);
    }

    internal bool TestRename(string path, string newName) => RenameTo(path, newName);

    internal void TestScroll(double offset)
    {
        FileList.UpdateLayout();
        FindDescendant<ScrollViewer>(FileList)?.ChangeView(null, offset, null, disableAnimation: true);
    }

    /// <summary>一覧の行を選ぶ。複数は「名前|名前」、全部は「*」。省略で解除。</summary>
    internal bool TestSelect(string? name)
    {
        var items = (FileList.ItemsSource as IEnumerable<FileEntry>)?.ToList() ?? [];
        if (name is not null && (name == "*" || name.Contains('|')))
        {
            var names = name == "*" ? null : name.Split('|').ToHashSet();
            FileList.SelectedItems.Clear();
            foreach (var e in items.Where(e => names is null || names.Contains(e.Name))) FileList.SelectedItems.Add(e);
            return true;
        }
        var entry = items.FirstOrDefault(e => e.Name == name);
        FileList.SelectedItem = entry;
        return name is null || entry is not null;
    }

    internal void TestSelectTab(int index)
        => FolderTabs.SelectedIndex = Math.Clamp(index, 0, FolderTabs.TabItems.Count - 1);

    /// <summary>タブの並べ替え（ドラッグの結果と同じ: 取り除いて挿入し、選択は動かしたタブのまま）。</summary>
    internal void TestMoveTab(int from, int to)
    {
        var n = FolderTabs.TabItems.Count;
        if (from < 0 || from >= n || to < 0 || to >= n) return;
        var item = FolderTabs.TabItems[from];
        var selected = FolderTabs.SelectedItem;
        FolderTabs.TabItems.RemoveAt(from);
        FolderTabs.TabItems.Insert(to, item);
        FolderTabs.SelectedItem = selected;
    }

    internal object TestTabDragState() => new
    {
        reorder = FolderTabs.CanReorderTabs,
        drag = FolderTabs.CanDragTabs,
        parts = new[] { "TabContainerGrid", "LeftContentColumn", "TabColumn", "AddButtonColumn", "RightContentColumn", "TabListView", "AddButton", "ScrollViewer" }
            .ToDictionary(n => n, n => FindByName(FolderTabs, n) is FrameworkElement fe ? $"{fe.ActualWidth:0}" : "-"),
        columns = FindByName(FolderTabs, "TabContainerGrid") is Microsoft.UI.Xaml.Controls.Grid g
            ? g.ColumnDefinitions.Select(c => $"{c.ActualWidth:0}/{c.Width.Value:0}{c.Width.GridUnitType}").ToArray() : null,
        listItems = FolderTabs.TabItems.Count,
        lvItems = (FindByName(FolderTabs, "TabListView") as ListView)?.Items.Count,
        lvPanel = (FindByName(FolderTabs, "TabListView") as ListView) is { ItemsPanelRoot: Panel pnl } ? pnl.Children.Count : -1,
        lvDrop = (FindByName(FolderTabs, "TabListView") as ListView) is { } lv ? new { lv.CanReorderItems, lv.AllowDrop, lv.CanDragItems } : null,
    };

    private static DependencyObject? FindByName(DependencyObject root, string name)
    {
        var n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < n; i++)
        {
            var c = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (c is FrameworkElement fe && fe.Name == name) return c;
            var r = FindByName(c, name);
            if (r is not null) return r;
        }
        return null;
    }

    internal void TestCloseTab(int index)
    {
        if (index < 0 || index >= FolderTabs.TabItems.Count) return;
        CloseFolderTab((TabViewItem)FolderTabs.TabItems[index]);   // ×ボタン・Ctrl+W と同じ経路（ピン留めは閉じない）
    }

    internal void TestTogglePin(int index)
    {
        if (index >= 0 && index < FolderTabs.TabItems.Count) TogglePinned((TabViewItem)FolderTabs.TabItems[index]);
    }

    /// <summary>実際の当たり判定を通すダブルクリック（タブの位置を座標にして同じ処理へ）。</summary>
    internal bool TestTabDoubleClick(int index)
    {
        if (index < 0 || index >= FolderTabs.TabItems.Count) return false;
        var tab = (TabViewItem)FolderTabs.TabItems[index];
        var p = tab.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(tab.ActualWidth / 2, tab.ActualHeight / 2));
        foreach (var element in Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(p, Root))
            for (DependencyObject? o = element; o is not null; o = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(o))
                if (o is TabViewItem { Tag: FolderTabState } hit && FolderTabs.TabItems.Contains(hit)) { TogglePinned(hit); return true; }
        return false;
    }

    internal void TestAddGroup() => AddGroup($"グループ{GroupTabs.TabItems.Count + 1}");

    internal void TestSelectGroup(int index)
        => GroupTabs.SelectedIndex = Math.Clamp(index, 0, GroupTabs.TabItems.Count - 1);

    internal void TestSetPreview(bool on) => PreviewToggle.IsChecked = on;

    /// <summary>最大化／元に戻す（タイトルバーのボタンと同じ処理）。</summary>
    internal void TestMaximize(bool maximize)
    {
        if (AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter p) return;
        if (maximize) p.Maximize(); else p.Restore();
    }

    internal void TestResize(int width, int height)
        => AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));

    internal Task<bool> TestDropAsync(List<string> sources, string dest, bool move)
    {
        sources = sources.Where(p => FileOperations.IsMeaningful(p, dest, move)).ToList();
        return sources.Count == 0 ? Task.FromResult(false) : TransferAsync(sources, dest, move);
    }

    /// <summary>ウィンドウの中身を PNG に保存する。ウィンドウが前面になくても、他のウィンドウに隠れていても撮れる。</summary>
    internal async Task TestScreenshotAsync(string file)
    {
        var scale = Root.XamlRoot.RasterizationScale;
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(Root, (int)(Root.ActualWidth * scale), (int)(Root.ActualHeight * scale));
        var pixels = await bitmap.GetPixelsAsync();

        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels.ToArray());
        await encoder.FlushAsync();

        stream.Seek(0);
        var bytes = new byte[stream.Size];
        await stream.ReadAsync(bytes.AsBuffer(), (uint)stream.Size, InputStreamOptions.None);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        await File.WriteAllBytesAsync(file, bytes);
    }
}
