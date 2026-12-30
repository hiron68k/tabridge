using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Tabridge;

// 一覧の並べ替え: 列ヘッダーのクリックで、その列で昇順→もう一度クリックで降順。並べている列に ▲▼ を出す。
// 並べ方（列・向き）はタブごと（FolderTabState.Sort）で、設定に保存。新しいタブは名前の昇順。フォルダーは常に先。
// 並べ替えは一覧を読み直さず、メモリ上で並べ直す（選択・スクロール位置・アイコン・計算済みのサイズはそのまま）。
public sealed partial class MainWindow
{
    private void HeaderName_Tapped(object sender, TappedRoutedEventArgs e) => _ = ClickHeader(SortColumn.Name);

    /// <summary>ヘッダーのクリック: 別の列なら昇順、同じ列なら向きを入れ替える。</summary>
    private async Task ClickHeader(SortColumn column)
    {
        if (Environment.TickCount64 - _colDragEndedAt < 300) return; // 列の入れ替えドラッグの直後のクリックは並べ替えにしない
        if (CurrentState is not { } state) return;
        state.Sort = new SortOrder(column, state.Sort.Column == column && !state.Sort.Descending);
        ApplySortHeaders();
        ScheduleSave();
        // メディアの列で並べるには、全件のプロパティが要る（裏で読んでから並べる）
        var extra = ColumnDefs.IsExtra(column);
        if ((extra || ColumnDefs.IsMedia(column)) && FileList.ItemsSource is List<FileEntry> list)
        {
            StatusText.Text = extra ? "プロパティを読み込み中…" : "メディア情報を読み込み中…";
            await Task.Run(() => { foreach (var e in list) if (extra) e.LoadProps((int)column); else e.LoadMedia(); });
            foreach (var e in list) e.NotifyCells();
            StatusText.Text = _statusShown; // 読み込み中の表示を元に戻す
            RefreshSelectionStatus();
        }
        if (CurrentState == state) ResortList(); // 読み込み中に別のタブへ移っていたら、そのタブの一覧は触らない
    }
    /// <summary>並べている列の見出しに、山形の印（昇順は上向き、降順は下向き）を出す。</summary>
    private void ApplySortHeaders()
    {
        var order = CurrentState?.Sort ?? default;
        void Mark(FontIcon icon, SortColumn c)
        {
            icon.Glyph = order.Descending ? "\uE70D" : "\uE70E";
            icon.Visibility = c == order.Column ? Visibility.Visible : Visibility.Collapsed;
        }
        Mark(HeaderNameMark, SortColumn.Name);
        foreach (var def in ColumnDefs.Every)
            if (_headerMarks.TryGetValue((int)def.Id, out var m)) Mark(m, def.Id); // 見出しは InitColumnOrder で作る（それ以前は何もしない）
    }

    /// <summary>今の一覧を並べ直す（読み直さない）。選択とスクロール位置は保つ。</summary>
    private void ResortList()
    {
        if (FileList.ItemsSource is not List<FileEntry> current || current.Count == 0) return;
        var selected = FileList.SelectedItems.OfType<FileEntry>().ToList();
        var scroller = FindDescendant<ScrollViewer>(FileList);
        var offset = scroller?.VerticalOffset ?? 0;

        var sorted = new List<FileEntry>(current);
        FileSorter.Sort(sorted, CurrentState?.Sort ?? default);
        _swappingList = true; // 並べ替えでプレビュー（再生中の動画）を作り直さない
        FileList.ItemsSource = sorted; // _listState・見張りの比較（SameEntries）も同じ並びで続く
        foreach (var entry in selected) FileList.SelectedItems.Add(entry);
        EndListSwap();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            FileList.UpdateLayout();
            if (selected.Count > 0)
            {
                // 選択中のファイルが見える位置へ（並びが変わると位置が大きく動くため。複数なら並び順で先頭のもの）
                var first = sorted.FirstOrDefault(selected.Contains);
                if (first != null) FileList.ScrollIntoView(first);
            }
            else scroller?.ChangeView(null, offset, null, disableAnimation: true);
        });
    }

    // ---- テストモード ----

    internal Task TestSortClick(string column) => ClickHeader(Enum.TryParse<SortColumn>(column == "date" ? "Modified" : column, ignoreCase: true, out var c) ? c : SortColumn.Name);

    internal object TestSortState() => new
    {
        column = (CurrentState?.Sort ?? default).Column.ToString(),
        descending = CurrentState?.Sort.Descending ?? false,
        headers = new[] { (HeaderNameText, HeaderNameMark) }.Concat(ColumnLayout.Instance.VisibleIds.Select(i => (_headerTexts[i], _headerMarks[i])))
            .Select(h => h.Item1.Text + (h.Item2.Visibility != Visibility.Visible ? "" : h.Item2.Glyph == "\uE70D" ? " ▼" : " ▲")).ToArray(),
    };
}
