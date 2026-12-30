using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Tabridge;

// 詳細表示の列: 名前以外の見出し（表示する列だけ）を左右にドラッグすると列が動く（名前は常に先頭で動かせない）。
// 8px 以上動かすとドラッグ扱い（それ未満は並べ替えのクリック）。ポインターが別の列の上を通ったらその場で入れ替える。
// 見出しは全列ぶんを最初に作って使い回し（ドラッグ中に作り直すとポインターの捕捉が切れる）、表示しない列は Collapsed。
// 並びは全タブ共通で設定に保存。表示する列はタブごと（ヘッダーの右クリックで選ぶ。FolderTabState.ShownColumns）。
public sealed partial class MainWindow
{
    private int _colDragId = -1;          // 掴んでいる列の id（-1=なし）
    private double _colDragStartX;
    private bool _colDragging;
    private long _colDragEndedAt = -100000;

    private readonly Dictionary<int, Grid> _headerCells = new();
    private readonly Dictionary<int, TextBlock> _headerTexts = new();
    private readonly Dictionary<int, FontIcon> _headerMarks = new(); // 並べ替えの印
    private int _headerStructure = -1;

    private void InitColumnOrder()
    {
        foreach (var def in ColumnDefs.Every) CreateHeaderCell(def);
        ApplyHeaderWidths();
        ApplySortHeaders();
        InitColumnMenu();
    }

    /// <summary>列1つぶんの見出しを作る（表示するまでは Collapsed）。</summary>
    private void CreateHeaderCell(ColumnDef def)
    {
        var colId = (int)def.Id;
        var text = new TextBlock { Text = def.Title, Opacity = 0.7, Margin = new Thickness(0, 6, 0, 6), FontSize = AppFont.Current?.Size ?? 14 };
        if (def.RightAligned) { text.HorizontalAlignment = HorizontalAlignment.Right; text.Margin = new Thickness(0, 6, 10, 6); } // 右寄せ（右端のつまみと重ならないよう余白）
        var resizer = new ColumnResizer();
        resizer.Dragged += d => ColumnLayout.Instance.Resize(colId, d);
        var cell = new Grid { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), Visibility = Visibility.Collapsed };
        cell.Children.Add(text);
        var mark = new FontIcon { FontSize = 8, Opacity = 0.7, Margin = new Thickness(0, 2, 0, 0), IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
        cell.Children.Add(mark);
        _headerMarks[colId] = mark;
        cell.Children.Add(resizer);
        cell.Tapped += (_, _) => _ = ClickHeader(def.Id);
        cell.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(cell).Properties.IsLeftButtonPressed) return;
            ColDragBegin(colId, e.GetCurrentPoint(ListHeader).Position.X);
            cell.CapturePointer(e.Pointer);
        };
        cell.PointerMoved += (_, e) => { if (_colDragId == colId) ColDragMove(e.GetCurrentPoint(ListHeader).Position.X); };
        cell.PointerReleased += (_, e) => { if (_colDragId == colId) { ColDragEnd(); cell.ReleasePointerCaptures(); } };
        cell.PointerCaptureLost += (_, _) => { if (_colDragId == colId) ColDragEnd(); };
        cell.PointerCanceled += (_, _) => { if (_colDragId == colId) ColDragEnd(); };
        _headerCells[colId] = cell;
        _headerTexts[colId] = text;
        HeaderCells.Children.Add(cell);
        _headerStructure = -1; // 見出しを作る前に走った分は無効。次の ApplyHeaderWidths で必ず配置し直す
    }

    private void NameResizer_Dragged(double delta) => ColumnLayout.Instance.Resize(0, delta);

    /// <summary>列ヘッダーの並び・幅・表示を ColumnLayout（各行と共有）に合わせる。</summary>
    private void ApplyHeaderWidths()
    {
        var layout = ColumnLayout.Instance;
        HeaderNameCol.Width = layout.NameWidth;
        var ids = layout.VisibleIds;
        if (_headerStructure != layout.Structure || HeaderCells.ColumnDefinitions.Count != ids.Length)
        {
            _headerStructure = layout.Structure;
            HeaderCells.ColumnDefinitions.Clear();
            foreach (var _ in ids) HeaderCells.ColumnDefinitions.Add(new ColumnDefinition());
            foreach (var (id, cell) in _headerCells)
            {
                var slot = Array.IndexOf(ids, id);
                cell.Visibility = slot >= 0 ? Visibility.Visible : Visibility.Collapsed;
                Grid.SetColumn(cell, Math.Max(0, slot));
            }
        }
        for (var i = 0; i < ids.Length; i++) HeaderCells.ColumnDefinitions[i].Width = new GridLength(layout.WidthOf(ids[i]));
    }

    // ---- 表示する列の選択（ヘッダーの右クリック。タブごと） ----

    private void InitColumnMenu()
    {
        ListHeader.RightTapped += (_, e) =>
        {
            if (CurrentState is null) return;
            var menu = BuildColumnMenu();
            menu.ShowAt(ListHeader, e.GetPosition(ListHeader));
            e.Handled = true;
        };
    }

    private MenuFlyout BuildColumnMenu()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(new ToggleMenuFlyoutItem { Text = "名前", IsChecked = true, IsEnabled = false });
        var media = false;
        foreach (var def in ColumnDefs.All)
        {
            if (def.Media && !media) { menu.Items.Add(new MenuFlyoutSeparator()); media = true; }
            var colId = (int)def.Id;
            var item = new ToggleMenuFlyoutItem { Text = def.Title, IsChecked = ColumnLayout.Instance.IsVisible(colId) };
            item.Click += (_, _) => SetColumnVisible(colId, item.IsChecked);
            menu.Items.Add(item);
        }
        // 「その他…」で足した列（どれかのタブで使っているものだけ）と、項目を選ぶ画面
        var used = UsedColumnIds();
        var extras = ColumnDefs.Extras.Where(d => used.Contains((int)d.Id)).ToList();
        if (extras.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var def in extras)
        {
            var colId = (int)def.Id;
            var item = new ToggleMenuFlyoutItem { Text = def.Title, IsChecked = ColumnLayout.Instance.IsVisible(colId) };
            item.Click += (_, _) => SetColumnVisible(colId, item.IsChecked);
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var other = new MenuFlyoutItem { Text = "その他…" };
        other.Click += (_, _) => _ = ShowColumnPickerAsync();
        menu.Items.Add(other);
        return menu;
    }

    /// <summary>全作業グループのタブのどれかで表示している列の id。</summary>
    private HashSet<int> UsedColumnIds()
    {
        var active = GroupTabs.SelectedItem as TabViewItem;
        return GroupTabs.TabItems.OfType<TabViewItem>()
            .SelectMany(g => ReferenceEquals(g, active) ? FolderTabs.TabItems.OfType<TabViewItem>() : ((WorkGroup)g.Tag).Tabs)
            .SelectMany(t => ((FolderTabState)t.Tag).ShownColumns)
            .ToHashSet();
    }

    /// <summary>今のタブで列 id を表示／非表示にして保存する。</summary>
    internal void SetColumnVisible(int id, bool visible)
    {
        if (CurrentState is not { } state || !ColumnDefs.IsKnown(id)) return;
        var shown = state.ShownColumns.Where(c => c != id).ToList();
        if (visible) shown.Add(id); // 足した列は右端に付く
        state.ShownColumns = shown;
        ColumnLayout.Instance.SetShown(shown);
        ScheduleSave();
    }

    private void ColDragBegin(int id, double x) { _colDragId = id; _colDragStartX = x; _colDragging = false; }

    private void ColDragMove(double x)
    {
        if (_colDragId < 0) return;
        if (!_colDragging)
        {
            if (Math.Abs(x - _colDragStartX) < 8) return;
            _colDragging = true;
        }
        if (ColumnLayout.Instance.Move(_colDragId, SlotAt(x)))
        {
            if (CurrentState is { } st) st.ShownColumns = ColumnLayout.Instance.Shown; // 並びはタブごと
            ScheduleSave();
        }
    }

    private void ColDragEnd()
    {
        if (_colDragging) _colDragEndedAt = Environment.TickCount64;
        _colDragId = -1;
        _colDragging = false;
    }

    /// <summary>ヘッダー内の x 座標（ListHeader の左端が 0）が、表示中の列の何番目（1〜）か。</summary>
    private static int SlotAt(double x)
    {
        var layout = ColumnLayout.Instance;
        double left = 12 + layout.NameWidth.Value + 8; // ヘッダーの左余白 ＋ 名前の幅 ＋ 列の間隔
        var ids = layout.VisibleIds;
        for (var slot = 1; slot <= ids.Length; slot++)
        {
            var right = left + layout.WidthOf(ids[slot - 1]);
            if (x < right + 4) return slot;
            left = right + 8;
        }
        return Math.Max(1, ids.Length);
    }

    // ---- テストモード用 ----

    /// <summary>ヘッダーの右クリックメニューの項目（✓ 付きは表示中。区切りは "-"）。</summary>
    internal object TestColumnMenu() => BuildColumnMenu().Items.Select(i => i switch
    {
        ToggleMenuFlyoutItem t => (t.IsChecked ? "✓ " : "") + t.Text,
        MenuFlyoutItem m => m.Text,
        _ => "-",
    }).ToArray();

    /// <summary>列 id を fromX から toX へドラッグしたことにする（ListHeader 内の x 座標）。</summary>
    internal object TestColumnDrag(int id, double fromX, double toX)
    {
        ColDragBegin(id, fromX);
        ColDragMove(toX);
        ColDragEnd();
        return TestColumnState();
    }

    internal object TestColumnState()
    {
        var layout = ColumnLayout.Instance;
        ListHeader.UpdateLayout();
        var ids = layout.VisibleIds;
        var row = FileList.ContainerFromIndex(0) is ListViewItem item ? FindFirstRowCells(item) : null;
        if (row is not null) row.UpdateLayout();
        double Left(FrameworkElement e) => Math.Round(e.TransformToVisual(ListHeader).TransformPoint(new Windows.Foundation.Point(0, 0)).X);
        return new
        {
            shown = ids,
            headerTitles = ids.Select(i => _headerTexts[i].Text).ToArray(),
            headerLeft = ids.Select(i => Left(_headerCells[i])).ToArray(),
            headerWidth = ids.Select(i => Math.Round(_headerCells[i].ActualWidth)).ToArray(),
            rowTexts = row?.Children.OfType<TextBlock>().Select(t => t.Text).ToArray(),
            rowLeft = row?.Children.OfType<TextBlock>().Select(Left).ToArray(),
            listRight = ListRight,
            emptyHeaderHit = HeaderEmptyHit(),
        };
    }

    /// <summary>見出しの右の空き（列の無い所）が当たり判定を持つか（右クリックのメニューを出せるか）。</summary>
    private bool HeaderEmptyHit()
    {
        var p = ListHeader.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(ListHeader.ActualWidth - 6, 8));
        return Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(p, ListHeader).Contains(ListHeader);
    }

    private static RowCells? FindFirstRowCells(DependencyObject root)
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (c is RowCells g) return g;
            if (FindFirstRowCells(c) is { } f) return f;
        }
        return null;
    }
}
