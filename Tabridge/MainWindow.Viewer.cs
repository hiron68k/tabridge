using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Tabridge;

// ビューアモード: 「ビューア」ボタンで、プレビューペインを出し、ファイル一覧をアイコン（タイル）表示に切り替える。
// 一覧は同じ ListView（FileList）を使い回し、項目のテンプレート・並べ方・枠だけを差し替える
// （選択・ドラッグ・右クリック・名前の変更などの処理をそのまま使うため）。画像・動画は中身のサムネイルを出す。
public sealed partial class MainWindow
{
    private bool _viewerMode;
    // 表示形式（0=アイコン大、1=アイコン中、2=詳細）はタブごとに、通常モードとビューアモードで別々に覚える（FolderTabState）
    private bool _viewReady;
    private int _listKind;       // 一覧に今当てている表示（0=詳細、1=タイル＝アイコン大、2=縦1列＝アイコン中）
    /// <summary>ビューアモードで、一覧が大きなタイル（アイコン: 大）か。</summary>
    private bool _tileView => ViewIndex == 0 || (!_viewerMode && ViewIndex == 1); // 通常モードの「中」は小さめのタイル
    /// <summary>ビューアモードで、一覧が縦1列（アイコン: 中。左にアイコン、右に名前と、その下に更新日時・種類・サイズ）か。</summary>
    private bool _rowView => _viewerMode && ViewIndex == 1;
    /// <summary>「詳細」を選んだときは、ペインは出したまま、一覧は通常の詳細表示。</summary>
    private double ThumbSize => _tileView ? Metrics.ImageSize : RowIconSize;
    private const double RowIconSize = 128; // RowTemplate のアイコンの大きさと合わせる
    private double _rowListWidth = DefaultRowListWidth; // アイコン: 中のときの一覧の幅（できるだけ狭くして、プレビューを広く取る）
    private const double DefaultRowListWidth = 364;
    private double MinListWidth => _rowView ? 200 : 400; // プレビューを広げたとき一覧に残す最小の幅
    private double _viewerListFrac = DefaultViewerListFrac; // ビューアモードで、一覧が本体（ツリーを除く）の幅に占める割合
    private const double DefaultViewerListFrac = 0.4;

    private ItemsPanelTemplate? _detailsPanel;
    private DataTemplate? _detailsTemplate;
    private Style? _detailsContainerStyle;
    private CancellationTokenSource? _thumbCts;

    private ViewerMetrics Metrics => (ViewerMetrics)Root.Resources["ViewerMetrics"];

    /// <summary>ビューアモードの ON/OFF に合わせて、一覧の見せ方を切り替える。</summary>
    private void ApplyViewerMode(bool on)
    {
        _viewerMode = on;
        SelectViewIndex(TabView(CurrentState, on));
        ApplyListStyle();
    }

    /// <summary>そのタブで使う表示形式。</summary>
    private int TabView(FolderTabState? state, bool viewer)
        => viewer ? state?.ViewerView ?? _viewerStart : state?.NormalView ?? 2;

    /// <summary>タブを切り替えたとき、そのタブの表示形式にする。</summary>
    private void ApplyTabView(FolderTabState state)
    {
        var view = TabView(state, _viewerMode);
        if (view == ViewIndex) return;
        SelectViewIndex(view);
        ApplyListStyle();
        AutoFitPreview();
    }

    private int _viewIndex = 2;
    /// <summary>一覧の表示形式（0=アイコン大、1=アイコン中、2=詳細）。ステータスバーの3つのトグルボタンと連動（どれか1つだけON）。</summary>
    private int ViewIndex
    {
        get => _viewIndex;
        set
        {
            _viewIndex = Math.Clamp(value, 0, 2);
            ViewBtn0.IsChecked = _viewIndex == 0;
            ViewBtn1.IsChecked = _viewIndex == 1;
            ViewBtn2.IsChecked = _viewIndex == 2;
        }
    }

    private void SelectViewIndex(int index) => ViewIndex = index; // イベントは Click だけなので、コードからの変更では発火しない

    private void ViewBtn_Click(object sender, RoutedEventArgs e)
    {
        var index = int.Parse((string)((FrameworkElement)sender).Tag);
        ViewIndex = index; // 押したものだけON（ONのものを押しても消えない）
        ViewerSizeChanged();
    }

    private void InitView()
    {
        _viewReady = true;
        SelectViewIndex(2);
        ApplyListStyle();
    }

    /// <summary>一覧をタイル表示にするか詳細表示にするか（ビューアモードの ON/OFF と、アイコンの大きさの選択「大／中／詳細」で決まる）。</summary>
    private void ApplyListStyle()
    {
        Metrics.Level = !_viewerMode && ViewIndex == 1 ? 1 : 0; // 通常モードの「中」＝小さめのタイル
        var tile = _tileView;
        var kind = tile ? 1 : _rowView ? 2 : 0;
        _detailsPanel ??= FileList.ItemsPanel;
        _detailsTemplate ??= FileList.ItemTemplate;
        _detailsContainerStyle ??= FileList.ItemContainerStyle;

        ListHeader.Visibility = kind == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (kind != _listKind) // 同じ表示のままなら差し替えない（一覧が作り直されて選択・スクロールが飛ぶため）
        {
            _listKind = kind;
            FileList.ItemsPanel = tile ? (ItemsPanelTemplate)FileListHost.Resources["TilePanel"] : _detailsPanel; // 縦1列は詳細と同じ縦積み
            FileList.ItemTemplate = kind switch { 1 => (DataTemplate)FileListHost.Resources["TileTemplate"], 2 => (DataTemplate)FileListHost.Resources["RowTemplate"], _ => _detailsTemplate };
            FileList.ItemContainerStyle = kind switch { 1 => (Style)FileListHost.Resources["TileContainerStyle"], 2 => (Style)FileListHost.Resources["RowContainerStyle"], _ => _detailsContainerStyle };
        }

        if (kind != 0) { StartThumbs(); if (tile) ScheduleTileHeight(); }
        else
        {
            _thumbCts?.Cancel();
            if (FileList.ItemsSource is IEnumerable<FileEntry> entries)
                foreach (var e in entries) e.Thumb = null; // 大きい画像は手放す
        }
    }

    private void ViewerSizeChanged()
    {
        if (!_viewReady) return;
        var index = ViewIndex;
        if (CurrentState is { } tab)
        {
            if (_viewerMode) tab.ViewerView = index; else tab.NormalView = index;
            ScheduleSave();
        }
        ApplyListStyle();
        AutoFitPreview(); // タイル⇔詳細で、一覧の幅の決め方（割合／列の合計）が変わる
    }

    /// <summary>今の一覧の大きい画像（サムネイル）を取得し直す。ビューアモードでなければ何もしない。</summary>
    private void StartThumbs()
    {
        _thumbCts?.Cancel();
        if (!(_tileView || _rowView) || FileList.ItemsSource is not List<FileEntry> entries) return;
        _thumbCts = new CancellationTokenSource();
        _ = LoadThumbsAsync(entries, (uint)ThumbSize, _thumbCts.Token);
    }

    private static async Task LoadThumbsAsync(List<FileEntry> entries, uint size, CancellationToken token)
    {
        // 先頭（見える所）から少しずつ進める。取得は IconService の中で1本ずつ直列に行われる
        for (var i = 0; i < entries.Count; i += 32)
        {
            if (token.IsCancellationRequested) return;
            await Task.WhenAll(entries.Skip(i).Take(32).Select(async e =>
            {
                var thumb = await IconService.GetThumbnailAsync(e, size);
                if (!token.IsCancellationRequested && thumb is not null) e.Thumb = thumb;
            }));
        }
    }

    // ItemsWrapGrid は全タイルを同じ大きさにそろえるので、名前を全部出す（折り返す）には、一番行数の多い名前に高さを合わせる。
    private void ScheduleTileHeight()
        => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, UpdateTileHeight);

    private void UpdateTileHeight()
    {
        if (!_tileView || FileList.ItemsPanelRoot is not ItemsWrapGrid panel) return;
        var probe = new TextBlock
        {
            FontSize = ((AppFont)Root.Resources["AppFont"]).Size,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Width = Metrics.TileWidth,
        };
        var textHeight = 24.0; // 名前の変更中の TextBox の高さ以上
        if (FileList.ItemsSource is IEnumerable<FileEntry> entries)
            foreach (var e in entries)
            {
                if (e.Name.Length <= 8) continue; // 1行に収まる長さは測らない
                probe.Text = e.Name;
                probe.Measure(new Windows.Foundation.Size(Metrics.TileWidth, double.PositiveInfinity));
                if (probe.DesiredSize.Height > textHeight) textHeight = probe.DesiredSize.Height;
            }
        // 名前の下の「更新日時・サイズ」（幅が足りなければ2行）と、検索結果・ブックマークなら場所（1行）
        double Small(string text)
        {
            var line = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Text = text };
            line.Measure(new Windows.Foundation.Size(Metrics.TileWidth, double.PositiveInfinity));
            return line.DesiredSize.Height;
        }
        var metaHeight = Small("2026/12/28\u00A023:59\u3000" + "1,023.9\u00A0MB"); // 一番長くなる形
        var hasLocation = _searchText.Length > 0
            || (FileList.ItemsSource is IEnumerable<FileEntry> found && found.Any(e => e.Location.Length > 0));
        if (hasLocation) metaHeight += 4 + Small("場所");
        // 画像 ＋ 間隔4 ＋ 名前 ＋ 間隔4 ＋ 情報 ＋ 枠の余白（Padding 4×2 ＋ Margin 2×2）
        panel.ItemHeight = Metrics.ImageSize + 4 + textHeight + 4 + metaHeight + 12;
    }

    internal void TestTheme(string name) => Root.RequestedTheme = name switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };

    internal void TestViewerSize(int index) { ViewIndex = index; ViewerSizeChanged(); }

    private object TestViewerState()
    {
        var entries = FileList.ItemsSource as IEnumerable<FileEntry> ?? [];
        return new
        {
            on = _viewerMode,
            tile = _tileView,
            row = _rowView,
            rowListWidth = _rowListWidth,
            size = ViewIndex,
            tileWidth = Metrics.TileWidth,
            imageSize = Metrics.ImageSize,
            headerVisible = ListHeader.Visibility == Visibility.Visible,
            panel = FileList.ItemsPanelRoot?.GetType().Name,
            thumbs = entries.Count(e => e.Thumb is not null),
            listFrac = _viewerListFrac,
            listWidth = FileListHost.ActualWidth,
            itemHeight = (FileList.ItemsPanelRoot as ItemsWrapGrid)?.ItemHeight,
        };
    }
}
