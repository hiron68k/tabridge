using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using VirtualKey = Windows.System.VirtualKey;

namespace Tabridge;

// 検索ボックス: 今のフォルダー以下（サブフォルダーも）から、名前に文字を含むファイル・フォルダーを探して、一覧に結果を出す。
//  - 入力して少し待つ（または Enter）と検索。空にする／Esc／別のフォルダーへ移動で、検索を終えて元の一覧に戻る。
//  - 一覧は RefreshAsync が検索結果に差し替える（名前の変更・削除の後の読み直しでは再検索）。
//  - 見つかった分から一覧に出し、終わったら並べ替える。走査は FolderSearch.cs（SSD では並列）。
//  - 隠し・システムは一覧と同じく除く。大文字小文字は区別しない。* と ? はワイルドカード。
public sealed partial class MainWindow
{
    private const int MaxSearchResults = 10000;

    // 検索の状態はタブごと（検索結果のタブを残したまま、場所を別のタブで開ける）
    private string _searchText
    {
        get => CurrentState?.SearchText ?? "";                  // 検索中の文字（空なら検索していない）
        set { if (CurrentState is { } s) s.SearchText = value; }
    }

    private string? _searchPath
    {
        get => CurrentState?.SearchPath;                        // 検索を始めたフォルダー
        set { if (CurrentState is { } s) s.SearchPath = value; }
    }

    private CancellationTokenSource? _loadCts;
    private DispatcherQueueTimer? _searchTypingTimer;

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return; // こちらから書き換えたときは無視
        // 打つたびに検索しないよう、少し待ってから検索する
        _searchTypingTimer ??= CreateSearchTypingTimer();
        _searchTypingTimer.Stop();
        _searchTypingTimer.Start();
    }

    private DispatcherQueueTimer CreateSearchTypingTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(450);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => ApplySearch(SearchBox.Text);
        return timer;
    }

    private void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        _searchTypingTimer?.Stop();
        ApplySearch(sender.Text);
    }

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        ClearSearch();
        FileList.Focus(FocusState.Programmatic);
    }

    /// <summary>検索を始める／変える。空なら検索を終える。</summary>
    private void ApplySearch(string text)
    {
        text = text.Trim();
        if (CurrentState is not { } state || text == _searchText) return;
        if (IsVirtualView(state.Path))
        {
            StatusText.Text = "フォルダーを開いてから検索してください";
            SearchBox.Text = "";
            return;
        }
        _searchText = text;
        _searchPath = text.Length > 0 ? state.Path : null;
        Track(RefreshAsync());
    }

    /// <summary>座標の下が検索結果の「場所」（薄い文字）なら、その項目があるフォルダーと、項目自身のパス。</summary>
    private (string Folder, string File)? LocationAt(Windows.Foundation.Point position)
    {
        foreach (var element in VisualTreeHelper.FindElementsInHostCoordinates(position, Root))
        {
            if (element is not TextBlock { Name: "LocationText" }) continue;
            for (DependencyObject? o = element; o is not null; o = VisualTreeHelper.GetParent(o))
                if (o is ListViewItem { Content: FileEntry entry })
                {
                    var folder = Path.GetDirectoryName(entry.FullPath.TrimEnd('\\', '/'));
                    return folder is not null && Directory.Exists(folder) ? (folder, entry.FullPath) : null;
                }
        }
        return null;
    }

    /// <summary>
    /// 検索結果の「場所」をダブルクリックしたら、そのフォルダーをこのタブで開き（検索は終わる）、その項目を選択する。
    /// ファイル自体は開かない。開いたら true。中クリックは新しいタブ（Mouse.cs）。
    /// </summary>
    private bool OpenLocationAt(Windows.Foundation.Point position)
    {
        if (LocationAt(position) is not var (folder, file)) return false;
        if (CurrentState is { } state) state.PendingSelect = file;
        Navigate(folder);
        return true;
    }

    /// <summary>検索を終えて、元の一覧に戻す。</summary>
    private void ClearSearch()
    {
        _searchTypingTimer?.Stop();
        var wasSearching = _searchText.Length > 0;
        ClearSearchState();
        if (wasSearching) Refresh();
    }

    /// <summary>検索の状態と検索ボックスを空にする（一覧は更新しない）。</summary>
    private void ClearSearchState()
    {
        _searchText = "";
        _searchPath = null;
        SearchBox.Text = "";
    }

    /// <summary>
    /// 検索で見つかった項目の受け皿。検索のスレッドが入れ、UI は途中でも取り出して一覧へ足せる。
    /// </summary>
    private sealed class SearchHits
    {
        private readonly List<FileEntry> _all = [];
        private int _taken;

        public int Count { get { lock (_all) return _all.Count; } }

        /// <summary>足す。上限に達したら false（検索を打ち切る）。</summary>
        public bool Add(FileEntry entry)
        {
            lock (_all)
            {
                if (_all.Count < MaxSearchResults) _all.Add(entry);
                return _all.Count < MaxSearchResults;
            }
        }

        /// <summary>前に取り出したあとに増えた分。</summary>
        public List<FileEntry> TakeNew()
        {
            lock (_all)
            {
                var added = _all.GetRange(_taken, _all.Count - _taken);
                _taken = _all.Count;
                return added;
            }
        }

        public List<FileEntry> ToList() { lock (_all) return [.. _all]; }
    }

    /// <summary>root 以下から、名前に text を含む項目を探す（スレッドプールで実行）。</summary>
    private static List<FileEntry> SearchEntries(string root, string text, SortOrder order, SearchHits hits, CancellationToken token, out string? error)
    {
        error = null;
        try
        {
            FolderSearch.Run(root, text, FolderSearch.DegreeFor(root), hits.Add, token, HiddenItems.Show);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException)
        {
            error = $"検索できません: {ex.Message}";
        }

        // 一覧と同じ並び（FileSorter。同じ値のときは場所の順）
        var list = hits.ToList();
        FileSorter.Sort(list, order);
        return list;
    }

    /// <summary>
    /// 検索中、250ms ごとに、見つかった数を状態表示に出し、増えた分を一覧（shown）の末尾へ足す。
    /// 並べ替えは検索が終わってから。
    /// </summary>
    private DispatcherQueueTimer StartSearchProgress(int generation, SearchHits hits, ObservableCollection<FileEntry> shown, CancellationToken icons)
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(250);
        timer.Tick += (_, _) =>
        {
            if (generation != _loadGeneration) return;
            StatusText.Text = $"検索中… {hits.Count} 件";
            if (!ReferenceEquals(FileList.ItemsSource, shown)) return;
            var added = hits.TakeNew();
            if (added.Count == 0) return;
            ApplyCutState(added);
            var first = shown.Count == 0;
            foreach (var entry in added) shown.Add(entry);
            _ = LoadIconsAsync(added, icons);
            if (first) ScheduleTileHeight();
        };
        timer.Start();
        return timer;
    }

    // ---- テストモード用 ----

    /// <summary>検索ボックスに入力して検索する（待たずにすぐ実行。空文字で解除）。</summary>
    /// <summary>
    /// 検索結果の指定の行の「場所」の薄い文字を、ダブルクリック（double）または中クリック（middle）したのと同じ。
    /// 実際の当たり判定を通る。
    /// </summary>
    internal bool TestLocationClick(string name, string kind)
    {
        var entry = (FileList.ItemsSource as IEnumerable<FileEntry>)?.FirstOrDefault(e => e.Name == name && e.Location.Length > 0);
        if (entry is null) return false;
        FileList.ScrollIntoView(entry);
        FileList.UpdateLayout();
        if (FileList.ContainerFromItem(entry) is not ListViewItem container) return false;
        var text = FindNamed<TextBlock>(container, "LocationText");
        if (text is null) return false;
        var center = text.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(text.ActualWidth / 2, text.ActualHeight / 2));
        return kind == "middle"
            ? HandleMouseButton(middle: true, xButton1: false, xButton2: false, center)
            : OpenLocationAt(center);
    }

    internal void TestSearch(string text)
    {
        SearchBox.Text = text;
        _searchTypingTimer?.Stop();
        if (text.Trim().Length == 0) ClearSearch();
        else ApplySearch(text);
    }
}
