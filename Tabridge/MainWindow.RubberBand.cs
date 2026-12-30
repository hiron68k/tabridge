using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Tabridge;

// 範囲選択: 一覧の空いている所（最後の行より下、詳細表示では列より右、タイル表示ではタイルの無い所）から
// ドラッグすると、矩形に触れた項目を選択する。Ctrl を押して始めると、もとの選択に足す。
// 矩形の端が一覧の上下の外へ出ると、その向きへ自動でスクロールする。
// 仮想化で見えていない行も選べるよう、項目の位置は「中身の座標」（スクロール量を含む）で、行の大きさから計算する。
public sealed partial class MainWindow
{
    private bool _bandActive;
    private bool _bandMoved;
    private DateTime _bandEnded = DateTime.MinValue;
    private Windows.Foundation.Point _bandAnchor;   // 押した位置（中身の座標）
    private Windows.Foundation.Point _bandCurrent;  // いまの位置（一覧の座標＝見えている範囲の中）
    private HashSet<FileEntry> _bandBase = [];
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _bandScrollTimer;

    private void InitRubberBand()
    {
        FileList.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(FileList_BandMoved), true);
        FileList.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => EndBand()), true);
        FileList.PointerCaptureLost += (_, _) => EndBand();
        FileList.PointerCanceled += (_, _) => EndBand();
    }

    /// <summary>押した場所が範囲選択の開始に使える空きなら、開始する。</summary>
    private bool TryBeginBand(Windows.Foundation.Point rootPos, Windows.Foundation.Point listPos, bool ctrl, bool shift, Microsoft.UI.Xaml.Input.Pointer? pointer)
    {
        if (_bandActive || _editing is not null || shift || FileList.ItemsSource is not IReadOnlyList<FileEntry>) return false;
        if (FindDescendant<ScrollViewer>(FileList) is not { } scroller) return false;

        // 詳細表示の行は列の右端まで（それより右は行ではないので、空きになる）
        foreach (var element in VisualTreeHelper.FindElementsInHostCoordinates(rootPos, Root))
            for (DependencyObject? o = element; o is not null; o = VisualTreeHelper.GetParent(o))
            {
                if (o is ScrollBar or ListViewItem) return false;
            }

        _bandBase = ctrl ? FileList.SelectedItems.OfType<FileEntry>().ToHashSet() : [];
        if (!ctrl && FileList.SelectedItems.Count > 0) FileList.SelectedItems.Clear();

        _bandActive = true;
        _bandMoved = false;
        _bandAnchor = new Windows.Foundation.Point(listPos.X + scroller.HorizontalOffset, listPos.Y + scroller.VerticalOffset);
        _bandCurrent = listPos;
        if (pointer is not null) FileList.CapturePointer(pointer);
        return true;
    }

    private void FileList_BandMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_bandActive) return;
        if (!e.GetCurrentPoint(FileList).Properties.IsLeftButtonPressed) { EndBand(); return; }
        MoveBand(e.GetCurrentPoint(FileList).Position);
    }

    private void MoveBand(Windows.Foundation.Point listPos)
    {
        _bandCurrent = listPos;
        // 数px動くまでは、ただのクリック
        if (!_bandMoved && FileList.IsLoaded && FindDescendant<ScrollViewer>(FileList) is { } s0)
        {
            var dx = listPos.X + s0.HorizontalOffset - _bandAnchor.X;
            var dy = listPos.Y + s0.VerticalOffset - _bandAnchor.Y;
            if (dx * dx + dy * dy < 16) return;
            _bandMoved = true;
        }
        UpdateBand();
        UpdateBandAutoScroll();
    }

    private void UpdateBandAutoScroll()
    {
        var outside = _bandCurrent.Y < 0 || _bandCurrent.Y > FileList.ActualHeight;
        if (!outside) { _bandScrollTimer?.Stop(); return; }
        if (_bandScrollTimer is null)
        {
            _bandScrollTimer = DispatcherQueue.CreateTimer();
            _bandScrollTimer.Interval = TimeSpan.FromMilliseconds(40);
            _bandScrollTimer.Tick += (_, _) =>
            {
                if (!_bandActive || FindDescendant<ScrollViewer>(FileList) is not { } sc) { _bandScrollTimer?.Stop(); return; }
                var over = _bandCurrent.Y < 0 ? _bandCurrent.Y : _bandCurrent.Y - FileList.ActualHeight;
                var step = Math.Clamp(over, -60, 60);
                sc.ChangeView(null, sc.VerticalOffset + step, null, disableAnimation: true);
                UpdateBand();
            };
        }
        _bandScrollTimer.Start();
    }

    private void EndBand()
    {
        if (!_bandActive) return;
        _bandActive = false;
        _bandScrollTimer?.Stop();
        BandRect.Visibility = Visibility.Collapsed;
        FileList.ReleasePointerCaptures();
        if (_bandMoved)
        {
            _bandEnded = DateTime.UtcNow; // 離したあとの Tapped を、名前の変更などに使わない
            FocusSelectedRow();
        }
    }

    /// <summary>選択した行へフォーカスを移す（範囲選択は空きを押すだけではフォーカスが移らない。一覧の差し替えでは逃げる）。
    /// 一覧が動かないよう、全体が見えている行に限る。</summary>
    private bool FocusSelectedRow()
    {
        foreach (var item in FileList.SelectedItems)
            if (FileList.ContainerFromItem(item) is ListViewItem row
                && row.TransformToVisual(FileList).TransformPoint(default).Y is var top && top >= 0 && top + row.ActualHeight <= FileList.ActualHeight)
            {
                return row.Focus(FocusState.Programmatic);
            }
        return false;
    }

    /// <summary>範囲選択の直後（離した位置の Tapped）か。</summary>
    private bool BandJustEnded() => (DateTime.UtcNow - _bandEnded).TotalMilliseconds < 400;

    /// <summary>項目の1マスの大きさ（余白を含む）と、1行に並ぶ数。詳細表示は1列。</summary>
    private bool TryGetCellMetrics(ScrollViewer scroller, out double cellW, out double cellH, out int cols)
    {
        cellW = cellH = 0; cols = 1;
        if (FileList.ItemsPanelRoot is not Panel panel) return false;
        var sample = panel.Children.OfType<FrameworkElement>().FirstOrDefault(c => c.ActualHeight > 0);
        if (sample is null) return false;
        cellH = sample.ActualHeight + sample.Margin.Top + sample.Margin.Bottom;
        if (panel is ItemsWrapGrid wrap && !double.IsNaN(wrap.ItemHeight)) cellH = wrap.ItemHeight;
        if (_tileView)
        {
            cellW = sample.ActualWidth + sample.Margin.Left + sample.Margin.Right;
            cols = Math.Max(1, (int)Math.Floor(scroller.ViewportWidth / Math.Max(1, cellW)));
        }
        else
        {
            cellW = scroller.ViewportWidth;
        }
        return cellH > 0;
    }

    private void UpdateBand()
    {
        if (!_bandActive || !_bandMoved) return;
        if (FileList.ItemsSource is not IReadOnlyList<FileEntry> entries || FindDescendant<ScrollViewer>(FileList) is not { } scroller) return;

        var cur = new Windows.Foundation.Point(_bandCurrent.X + scroller.HorizontalOffset, _bandCurrent.Y + scroller.VerticalOffset);
        var x1 = Math.Min(_bandAnchor.X, cur.X); var x2 = Math.Max(_bandAnchor.X, cur.X);
        var y1 = Math.Min(_bandAnchor.Y, cur.Y); var y2 = Math.Max(_bandAnchor.Y, cur.Y);

        // 矩形の表示（見えている範囲に切る）
        var vx1 = Math.Max(0, x1 - scroller.HorizontalOffset); var vx2 = Math.Min(FileList.ActualWidth, x2 - scroller.HorizontalOffset);
        var vy1 = Math.Max(0, y1 - scroller.VerticalOffset); var vy2 = Math.Min(FileList.ActualHeight, y2 - scroller.VerticalOffset);
        BandRect.Visibility = Visibility.Visible;
        Canvas.SetLeft(BandRect, vx1); Canvas.SetTop(BandRect, vy1);
        BandRect.Width = Math.Max(0, vx2 - vx1); BandRect.Height = Math.Max(0, vy2 - vy1);

        if (!TryGetCellMetrics(scroller, out var cellW, out var cellH, out var cols)) return;
        var wanted = new HashSet<FileEntry>(_bandBase);
        var firstRow = Math.Max(0, (int)Math.Floor(y1 / cellH));
        var lastRow = (int)Math.Floor(y2 / cellH);
        for (var row = firstRow; row <= lastRow; row++)
            for (var col = 0; col < cols; col++)
            {
                var index = row * cols + col;
                if (index >= entries.Count) break;
                double left, right;
                if (_tileView) { left = col * cellW + 2; right = (col + 1) * cellW - 2; }   // タイル（余白2を除く）
                else { left = 0; right = ColumnLayout.Instance.Total + ListContentOffset; }   // 詳細: 列のある範囲
                if (x2 >= left && x1 <= right) wanted.Add(entries[index]);
            }

        // 選択の差分だけ更新する（全部消して入れ直すと、プレビューなどが毎回動く）
        var current = FileList.SelectedItems.OfType<FileEntry>().ToHashSet();
        foreach (var e in current.Where(e => !wanted.Contains(e)).ToList()) FileList.SelectedItems.Remove(e);
        foreach (var e in wanted.Where(e => !current.Contains(e))) FileList.SelectedItems.Add(e);
    }

    /// <summary>テスト用: 一覧の座標で、押す→動かす→離す。押した所が空きでなければ false。</summary>
    internal bool TestBand(double x1, double y1, double x2, double y2, bool ctrl)
    {
        var origin = FileList.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0));
        var start = new Windows.Foundation.Point(x1, y1);
        var root = new Windows.Foundation.Point(origin.X + x1, origin.Y + y1);
        if (!TryBeginBand(root, start, ctrl, shift: false, pointer: null)) return false;
        MoveBand(new Windows.Foundation.Point(x2, y2));
        EndBand();
        return true;
    }

    private object TestBandState() => new { active = _bandActive, moved = _bandMoved, selected = FileList.SelectedItems.Count };
}
