using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Tabridge;

public sealed partial class MainWindow : Window
{
    private static readonly string HomePath =
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private readonly AppSettings _settings = AppSettings.Load();

    private readonly WindowPlacement _placement;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _saveTimer;

    public MainWindow()
    {
        InitializeComponent();

        // 設定は変更のたびに少し待ってからまとめて保存する（強制終了されても失われにくい）
        _saveTimer = DispatcherQueue.CreateTimer();
        _saveTimer.Interval = TimeSpan.FromMilliseconds(500);
        _saveTimer.IsRepeating = false;
        _saveTimer.Tick += (_, _) => SaveNow();
        Closed += (_, _) => { _windowClosed = true; SaveNow(); };

        _placement = WindowPlacement.Attach(this, _settings, ScheduleSave);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));

        var version = $"Ver.{AppInfo.Version}";
        Title = $"Tabridge {version}";

        // タイトルバーをフォルダタブバーと兼用にする。ウィンドウを掴める領域はタブの右の空きだけにして、
        // タブ自体は通常の領域にする（タイトルバー扱いだとファイルのドラッグ＆ドロップを受けられない）
        ExtendsContentIntoTitleBar = true;
        InitCaptionRegions();
        InitMouse();
        InitCutWatch();
        InitContextMenu();
        InitRename();
        InitRubberBand();
        InitRightDrag();
        InitExternalDragUnlock();
        InitDropMark();
        InitRepeat();
        InitPc();
        ColumnLayout.Instance.PropertyChanged += (_, _) => { ApplyHeaderWidths(); AutoFitPreview(); };
        ApplyHeaderWidths();
        InitKeys();
        InitTypeAhead();
        InitGroupRename();
        InitPinnedTabs();
        InitTabGroups();
        InitFontSize();
        InitWheel();
        InitPreviewPointer();
        FileListHost.SizeChanged += (_, _) => UpdateVideoMaxHeight(); // 動画の枠の高さの上限（縦長の動画を全体表示で収める）
        InitVideoPointer();
        InitPreviewBar();
        _previewWidth = Math.Max(MinPreviewWidth, _settings.PreviewWidth);
        _previewGap = _settings.PreviewGap;
        _previewBottom = _settings.PreviewBottom;
        _previewBottomRatio = Math.Clamp(_settings.PreviewBottomRatio, 0.1, 0.9);
        InitView();
        InitSettings();
        InitExtraColumns();
        InitColumnOrder();

        BuildFolderTree();
        InitTreeWatch();

        GroupTabs.TabItemsChanged += (_, _) => ScheduleSave();
        FolderTabs.TabItemsChanged += (_, _) => ScheduleSave();

        // 前回の作業グループとタブを復元する。無ければ作業グループ1つ + ホームのタブ1つ
        if (!RestoreGroups())
            AddGroup("グループ1"); // 選択されると空のグループにホームのタブが作られる
    }

    // ---- 設定の保存・復元 ----

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveNow()
    {
        _saveTimer.Stop();
        _placement.WriteToSettings();

        var active = GroupTabs.SelectedItem as TabViewItem;
        _settings.Groups = GroupTabs.TabItems.OfType<TabViewItem>().Select(item =>
        {
            // 選択中のグループのタブは FolderTabs にあり、他のグループは WorkGroup に退避してある
            var live = ReferenceEquals(item, active);
            var group = (WorkGroup)item.Tag;
            var tabs = live ? FolderTabs.TabItems.OfType<TabViewItem>().ToList() : group.Tabs;
            var selected = live ? FolderTabs.SelectedItem as TabViewItem : group.Selected;
            return new GroupSettings
            {
                Name = GroupName(item),
                SelectedTab = Math.Max(0, selected is null ? 0 : tabs.IndexOf(selected)),
                Tabs = tabs.Select(t => ((FolderTabState)t.Tag).Path).ToList(),
                PinnedTabs = tabs.Select((t, i) => ((FolderTabState)t.Tag).Pinned ? i : -1).Where(i => i >= 0).ToList(),
                ViewerTabs = tabs.Select((t, i) => ((FolderTabState)t.Tag).ViewerMode ? i : -1).Where(i => i >= 0).ToList(),
                TabColumns = tabs.Select((t, i) => (i, c: ((FolderTabState)t.Tag).ShownColumns)).Where(x => !ColumnDefs.DefaultVisible.SequenceEqual(x.c)).ToDictionary(x => x.i, x => x.c.ToList()),
                TabSorts = tabs.Select((t, i) => (i, s: ((FolderTabState)t.Tag).Sort)).Where(x => x.s != default).ToDictionary(x => x.i, x => x.s),
                TabNormalViews = tabs.Select((t, i) => (i, v: ((FolderTabState)t.Tag).NormalView)).Where(x => x.v != 2).ToDictionary(x => x.i, x => x.v),
                TabViewerViews = tabs.Select((t, i) => (i, v: ((FolderTabState)t.Tag).ViewerView)).Where(x => x.v is not null).ToDictionary(x => x.i, x => x.v!.Value),
                Color = group.Color ?? "",
                Icon = group.Icon ?? "",
            };
        }).ToList();
        _settings.FontLevel = _fontLevel;
        _settings.ExtraColumns = ColumnDefs.Extras.Select(c => c.Property!).ToList();
        _settings.VideoRepeat = _videoRepeat;
        SaveSettingsFields();
        _settings.PreviewWidth = _previewWidth;
        _settings.PreviewGap = _previewGap;
        _settings.PreviewBottom = _previewBottom;
        _settings.PreviewBottomRatio = _previewBottomRatio;
        _settings.ActiveGroup = Math.Max(0, active is null ? 0 : GroupTabs.TabItems.IndexOf(active));
        _settings.Save();
    }

    /// <summary>保存済みの作業グループとフォルダタブを作る。復元できるものが無ければ false。</summary>
    private bool RestoreGroups()
    {
        if (_settings.Groups.Count == 0) return false;

        foreach (var saved in _settings.Groups)
        {
            var group = new WorkGroup();
            var byIndex = new Dictionary<int, TabViewItem>(); // 保存時の番号 → タブ（同じフォルダーのタブが複数あっても区別する）
            // 消えたフォルダーのタブは捨てる
            for (var i = 0; i < saved.Tabs.Count; i++)
            {
                var path = saved.Tabs[i];
                if (!IsVirtualView(path) && !Directory.Exists(path)) continue;
                var t = CreateFolderTab(path);
                if (saved.PinnedTabs.Contains(i)) SetPinned(t, true);
                if (saved.ViewerTabs.Contains(i)) ((FolderTabState)t.Tag).ViewerMode = true;
                if (saved.TabColumns.TryGetValue(i, out var cols)) ((FolderTabState)t.Tag).ShownColumns = cols.Where(ColumnDefs.IsKnown).Distinct().ToList();
                var sort = saved.TabSorts is null ? new SortOrder((SortColumn)_settings.SortColumn, _settings.SortDescending) : saved.TabSorts.GetValueOrDefault(i);
                if (sort.Column == SortColumn.Name || ColumnDefs.IsKnown((int)sort.Column)) ((FolderTabState)t.Tag).Sort = sort;
                ((FolderTabState)t.Tag).NormalView = Math.Clamp(saved.TabNormalViews is null ? _settings.NormalView : saved.TabNormalViews.GetValueOrDefault(i, 2), 0, 2);
                if (saved.TabViewerViews.TryGetValue(i, out var view)) ((FolderTabState)t.Tag).ViewerView = Math.Clamp(view, 0, 2);
                byIndex[i] = t;
                group.Tabs.Add(t);
            }
            if (group.Tabs.Count == 0) group.Tabs.Add(CreateFolderTab(GroupStartPath()));

            group.Selected = byIndex.GetValueOrDefault(saved.SelectedTab);

            group.Color = string.IsNullOrEmpty(saved.Color) ? null : saved.Color;
            group.Icon = string.IsNullOrEmpty(saved.Icon) ? null : saved.Icon;
            GroupTabs.TabItems.Add(NewGroupItem(string.IsNullOrEmpty(saved.Name) ? "グループ" : saved.Name, group));
        }
        GroupTabs.SelectedIndex = Math.Clamp(_settings.ActiveGroup, 0, GroupTabs.TabItems.Count - 1);
        return true;
    }

    // ---- 作業グループ ----

    private static TabViewItem NewGroupItem(string name, WorkGroup group)
    {
        var item = new TabViewItem
        {
            Header = name,
            Tag = group,
            IsClosable = false, // ×では閉じない（育てたグループを誤って消さないよう、右クリックの「閉じる」＋確認だけ）
        };
        ApplyGroupLook(item);
        item.Loaded += (_, _) => GroupTabFlip.Unflip(item);
        FollowFontSize(item);
        return item;
    }

    private void AddGroup(string name)
    {
        var tab = NewGroupItem(name, new WorkGroup());
        GroupTabs.TabItems.Add(tab);
        GroupTabs.SelectedItem = tab;
    }

    private void GroupTabs_AddTabButtonClick(TabView sender, object args)
        => AddGroup($"グループ{GroupTabs.TabItems.Count + 1}");

    private void GroupTabs_TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
        => CloseGroup(args.Tab);

    private void CloseGroup(TabViewItem tab)
    {
        if (GroupTabs.TabItems.Count > 1) GroupTabs.TabItems.Remove(tab); // グループは常に1つ以上
    }

    private bool _switchingGroup;

    /// <summary>作業グループを切り替え、フォルダタブ群を入れ替える。</summary>
    private void GroupTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ScheduleSave();
        UpdateGroupTitle();

        // 切替前のグループへ、いまのフォルダタブ群を退避する
        if (e.RemovedItems.FirstOrDefault() is TabViewItem { Tag: WorkGroup old })
        {
            SaveView(CurrentState);
            old.Tabs.Clear();
            old.Tabs.AddRange(FolderTabs.TabItems.OfType<TabViewItem>());
            old.Selected = FolderTabs.SelectedItem as TabViewItem;
        }

        if (GroupTabs.SelectedItem is not TabViewItem { Tag: WorkGroup group }) return;

        _switchingGroup = true;
        FolderTabs.TabItems.Clear();
        foreach (var t in group.Tabs) FolderTabs.TabItems.Add(t);
        _switchingGroup = false;

        if (FolderTabs.TabItems.Count == 0)
        {
            AddFolderTab(GroupStartPath()); // 空のグループ（新規作成直後）
            return;
        }
        FolderTabs.SelectedItem = group.Selected is not null && group.Tabs.Contains(group.Selected)
            ? group.Selected
            : group.Tabs[0];
        Refresh(); // 選択が変わらなかった場合も表示を更新する
    }

    // ---- フォルダタブ ----

    private FolderTabState? CurrentState => (FolderTabs.SelectedItem as TabViewItem)?.Tag as FolderTabState;

    private TabViewItem CreateFolderTab(string path)
    {
        var tab = new TabViewItem
        {
            Header = FolderName(path),
            IconSource = new SymbolIconSource { Symbol = Symbol.Folder },
            Tag = new FolderTabState { Path = path },
        };
        FollowFontSize(tab);
        AttachTabMenu(tab);
        return tab;
    }

    private void AddFolderTab(string path)
    {
        var tab = CreateFolderTab(path);
        FolderTabs.TabItems.Add(tab);
        FolderTabs.SelectedItem = tab; // SelectionChanged で表示される
    }

    private void FolderTabs_AddTabButtonClick(TabView sender, object args) => AddFolderTab(HomePath);

    private void FolderTabs_TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
        => CloseFolderTab(args.Tab);

    private void CloseFolderTab(TabViewItem tab)
    {
        if (tab.Tag is FolderTabState { Pinned: true }) { StatusText.Text = "ピン留めしたタブは閉じられません（ダブルクリックで解除）"; return; }
        FolderTabs.TabItems.Remove(tab);
        if (FolderTabs.TabItems.Count == 0) AddFolderTab(HomePath); // グループは常に1タブ以上
    }

    private void FolderTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 切り替える前のタブの、選択とスクロール位置を覚える（この時点ではまだ前のタブの一覧が出ている）
        if (!_switchingGroup && e.RemovedItems.FirstOrDefault() is TabViewItem { Tag: FolderTabState previous })
            SaveView(previous);
        if (!_switchingGroup) Refresh();
    }

    // ---- ナビゲーション ----

    /// <summary>現在のタブを指定フォルダへ移動する（履歴に積む）。</summary>
    private void Navigate(string path)
    {
        var state = CurrentState;
        if (state is null) return;
        string? selectFile = null;
        if (!IsVirtualView(path))
        {
            if (CleanPath(path) is not { } clean) { StatusText.Text = $"パスに使えない文字が含まれています: {path}"; return; }
            if (clean.Length == 0) return;
            path = clean;
            if (File.Exists(path))
            {
                // ファイルのパスなら、その親フォルダーを開いてファイルを選ぶ
                selectFile = path;
                path = Path.GetDirectoryName(path) ?? path;
            }
            if (!Directory.Exists(path))
            {
                StatusText.Text = $"フォルダーが見つかりません: {path}";
                return;
            }
            if (CheckFolderAccess(path) is { } denied) { StatusText.Text = denied; return; }   // 開けないフォルダーへは移動しない
        }
        if (string.Equals(state.Path, path, StringComparison.OrdinalIgnoreCase))
        {
            if (selectFile is not null) { state.PendingSelect = selectFile; Refresh(); }
            return;
        }
        if (state.Pinned) // ピン留めのタブは動かさず、別のタブで開く（すでに開いているタブがあればそれへ）
        {
            if (_noDuplicateTabs && SwitchToOpenTab(path, selectFile)) return;
            AddFolderTab(path);
            if (selectFile is not null && CurrentState is { } nt) nt.PendingSelect = selectFile;
            return;
        }
        if (selectFile is not null) state.PendingSelect = selectFile;

        state.Back.Push(state.Path);
        state.Forward.Clear();
        selectFile ??= ChildToReveal(state.Path, path);
        if (selectFile is not null) state.PendingSelect = selectFile;
        state.Path = path;
        Refresh();
    }

    /// <summary>親階層へ戻ったとき（上へ・戻る・アドレス入力）に、それまで開いていたフォルダー（<paramref name="to"/> 直下の、<paramref name="from"/> を含む子）を返す。親子でなければ null。</summary>
    internal static string? ChildToReveal(string from, string to)
    {
        if (IsVirtualView(from) || IsVirtualView(to)) return null;
        var root = to.TrimEnd('\\') + "\\";
        if (from.Length <= root.Length || !from.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
        var rest = from[root.Length..];
        var slash = rest.IndexOf('\\');
        return root + (slash < 0 ? rest : rest[..slash]);
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        var state = CurrentState;
        if (state is null || state.Back.Count == 0) return;
        state.Forward.Push(state.Path);
        var previous = state.Path;
        state.Path = state.Back.Pop();
        if (ChildToReveal(previous, state.Path) is { } child) state.PendingSelect = child;   // 親へ戻ったら、いたフォルダーを選ぶ
        Refresh();
    }

    private void ForwardButton_Click(object sender, RoutedEventArgs e)
    {
        var state = CurrentState;
        if (state is null || state.Forward.Count == 0) return;
        state.Back.Push(state.Path);
        state.Path = state.Forward.Pop();
        Refresh();
    }

    private void UpButton_Click(object sender, RoutedEventArgs e)
    {
        var state = CurrentState;
        var parent = state is null ? null : ParentOf(state.Path);
        if (parent is not null) Navigate(parent);
    }

    private void AddressBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) { EndAddressEdit(); FileList.Focus(FocusState.Programmatic); e.Handled = true; return; }   // 検索欄へフォーカスが飛ばないよう一覧へ戻す
        if (e.Key != VirtualKey.Enter) return;
        var text = AddressBox.Text;
        EndAddressEdit();
        FileList.Focus(FocusState.Programmatic);
        GoToTyped(text);
    }

    /// <summary>現在のタブの状態をUIへ反映する。一覧の読み込みは裏で行い、終わるのを待たない。</summary>
    private void Refresh() => Track(RefreshAsync());

    private int _loadGeneration;

    /// <summary>いま一覧（FileList）に表示しているフォルダータブ。切り替えるときに選択を覚えるのに使う。</summary>
    private FolderTabState? _listState;

    /// <summary>タブを離れる前に、一覧の選択とスクロール位置を覚えておく。</summary>
    private void SaveView(FolderTabState? state)
    {
        if (state is null || !ReferenceEquals(state, _listState) || IsPc(state.Path)) return;
        var scroller = FindDescendant<ScrollViewer>(FileList);
        state.SavedView = new ViewSnapshot(
            state.Path,
            FileList.SelectedItems.OfType<FileEntry>().Select(e => e.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase),
            scroller?.VerticalOffset ?? 0);
    }
    private Task _loadTask = Task.CompletedTask;

    /// <summary>実行中の読み込みを覚えておく（テストモードが「落ち着くまで待つ」ため）。</summary>
    private void Track(Task task) => _loadTask = Task.WhenAll(_loadTask, task);

    /// <summary>読み込みがすべて終わるまで待つ（テストモード用）。</summary>
    internal async Task TestSettledAsync()
    {
        while (true)
        {
            var task = _loadTask;
            try { await task; } catch { /* 失敗は各所で表示済み */ }
            if (task == _loadTask) return;
        }
    }

    /// <summary>アドレス欄・ボタン・タブ名・ツリー・保存・見張りなど、一覧の中身以外を反映する。</summary>
    private void ApplyChrome(FolderTabState state)
    {
        var isPc = IsPc(state.Path);
        ColumnLayout.Instance.SetShown(state.ShownColumns); // 表示する列はタブごと
        ApplySortHeaders(); // 並べ方もタブごと
        if ((PreviewToggle.IsChecked == true) != state.ViewerMode)   // ビューアモードもタブごと
        {
            _applyingTabViewer = true;
            try { PreviewToggle.IsChecked = state.ViewerMode; }
            finally { _applyingTabViewer = false; }
        }
        ApplyTabView(state);                  // 表示形式もタブごと
        NotifySizeNavigated(state.Path);
        if (!_addressEditing) AddressBox.Text = state.Path; // 入力中に自動反映の読み直しが来ても、打っている途中の文字を消さない
        BuildBreadcrumb(state.Path);
        UpdateGroupTitle();
        BackButton.IsEnabled = state.Back.Count > 0;
        ForwardButton.IsEnabled = state.Forward.Count > 0;
        UpButton.IsEnabled = ParentOf(state.Path) is not null;
        FileListHost.Visibility = isPc ? Visibility.Collapsed : Visibility.Visible;
        PcView.Visibility = isPc ? Visibility.Visible : Visibility.Collapsed;
        if (FolderTabs.SelectedItem is TabViewItem tab) tab.Header = FolderName(state.Path);
        SearchBox.PlaceholderText = $"{FolderName(state.Path)}の検索";
        if (SearchBox.Text != state.SearchText) SearchBox.Text = state.SearchText; // タブを切り替えたら、そのタブの検索に合わせる

        SyncTree(state.Path);
        ScheduleSave();
        UpdateWatcher(state.Path);
    }

    /// <summary>
    /// 一覧を読み直して反映する。大きなフォルダーでも UI が止まらないよう、読み込みはスレッドプールで行う
    /// （150ms 以内に終われば一覧は書き換わるまで前のまま。超えたら空にして「読み込み中…」）。
    /// keepView ならスクロール位置と選択を保つ。onlyIfChanged なら、中身（パス・更新日時・サイズ）が同じとき何もしない。
    /// 途中で別のフォルダーへ移った場合は、古い読み込みの結果は捨てる。
    /// </summary>
    private async Task RefreshAsync(bool keepView = false, bool onlyIfChanged = false)
    {
        var state = CurrentState;
        if (state is null) return;
        var path = state.Path;

        // 検索したフォルダーから離れたら、検索は終わり
        if (_searchText.Length > 0 && !string.Equals(_searchPath, path, StringComparison.OrdinalIgnoreCase)) ClearSearchState();

        double offset = 0;
        HashSet<string>? selected = null;
        ScrollViewer? scroller = null;
        var restoreView = keepView;
        if (keepView)
        {
            scroller = FindDescendant<ScrollViewer>(FileList);
            offset = scroller?.VerticalOffset ?? 0;
            selected = FileList.SelectedItems.OfType<FileEntry>().Select(e => e.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        else if (state.SavedView is { } saved)
        {
            // 別のタブから戻ってきたとき: 離れるときの選択とスクロール位置を戻す（1回だけ。同じフォルダーのときのみ）
            state.SavedView = null;
            if (string.Equals(saved.Path, path, StringComparison.OrdinalIgnoreCase) && state.PendingSelect is null && !IsPc(path))
            {
                selected = saved.Selected;
                offset = saved.Offset;
                scroller = FindDescendant<ScrollViewer>(FileList);
                restoreView = true;
            }
        }

        if (IsPc(path))
        {
            _loadCts?.Cancel(); // 実行中の検索を止める
            _loadGeneration++;
            ApplyChrome(state);
            FileList.ItemsSource = new List<FileEntry>();
            _listState = null;
            _iconCts?.Cancel();
            await ShowPcAsync();
            return;
        }

        // 見張りからの読み直し（onlyIfChanged）は、移動の読み込みを打ち切らないよう世代を進めない
        var generation = onlyIfChanged ? _loadGeneration : ++_loadGeneration;
        if (!onlyIfChanged) ApplyChrome(state);

        var searchText = _searchText;
        var searching = searchText.Length > 0;
        if (!onlyIfChanged)
        {
            _loadCts?.Cancel();
            _loadCts = new CancellationTokenSource();
        }
        var token = _loadCts?.Token ?? CancellationToken.None;
        var hits = new SearchHits();
        var order = state.Sort;
        // 検索中に途中の結果を出す一覧（見張り・シェル操作の後の静かな読み直しでは出さない）
        var partial = searching && !onlyIfChanged ? new ObservableCollection<FileEntry>() : null;

        var load = Task.Run(() =>
        {
            try
            {
                var list = searching ? SearchEntries(path, searchText, order, hits, token, out var serr) : LoadEntries(path, order, out serr);
                return (list, serr);
            }
            catch (OperationCanceledException)
            {
                return (new List<FileEntry>(), (string?)null);
            }
            catch (Exception ex)
            {
                return (new List<FileEntry>(), DescribeOpenError(ex, path));
            }
        });
        if (!onlyIfChanged && await Task.WhenAny(load, Task.Delay(150)) != load)
        {
            if (generation != _loadGeneration) return;
            _iconCts?.Cancel();
            _iconCts = new CancellationTokenSource();
            if (partial is not null) FileList.ItemsSource = partial;
            else FileList.ItemsSource = new List<FileEntry>();
            _listState = partial is not null ? state : null;
            StatusText.Text = searching ? "検索中…" : "読み込み中…";
        }
        var progress = partial is not null ? StartSearchProgress(generation, hits, partial, _iconCts?.Token ?? CancellationToken.None) : null;
        var (entries, error) = await load;
        progress?.Stop();
        // 読み込み中にヘッダーがクリックされていたら、新しい並べ方で並べ直してから出す
        while (state.Sort != order)
        {
            var latest = order = state.Sort;
            await Task.Run(() => FileSorter.Sort(entries, latest));
        }
        if (generation != _loadGeneration || CurrentState != state || state.Path != path) return;

        if (onlyIfChanged)
        {
            if (FileList.ItemsSource is List<FileEntry> current && SameEntries(current, entries)) return;
            ApplyChrome(state);
        }

        foreach (var e in entries)
            if (e.IsDirectory && state.FolderSizes.TryGetValue(e.FullPath, out var kept) && kept.Modified == e.Modified)
                e.FolderSize = kept.Size; // 計算済みのサイズを戻す（フォルダーが変わっていなければ）
        ApplyCutState(entries);
        // 途中の結果を見ている間に選んだものは、並べ替えた一覧でも選んだままにする
        var picked = partial is not null && ReferenceEquals(FileList.ItemsSource, partial)
            ? FileList.SelectedItems.OfType<FileEntry>().ToList()
            : [];
        // 一覧の差し替えと選択の戻しが終わるまで、プレビューは触らない（一瞬「選択なし」になって、再生中の動画が最初に戻るため）
        _swappingList = true;
        var hadFocus = FocusIsIn(FileList); // 差し替えで行が作り直されると、フォーカスがタブへ逃げる
        FileList.ItemsSource = entries;
        _listState = state;
        if (state.PendingSelect is { } pending)
        {
            // 検索結果の場所から開いたときなど: 指定のファイルを選択状態にして、見える位置へ
            state.PendingSelect = null;
            var target = entries.FirstOrDefault(x => string.Equals(x.FullPath, pending, StringComparison.OrdinalIgnoreCase));
            if (target is not null)
            {
                restoreView = false; // 指定の項目へ移るので、元の選択・スクロール位置は戻さない
                FileList.SelectedItem = target;
                FileList.ScrollIntoView(target);
            }
        }
        if (error is not null) StatusText.Text = error;
        else SetStatusBase(searching
            ? $"{entries.Count} 件が見つかりました{(entries.Count >= MaxSearchResults ? "（上限に達したため一部のみ）" : "")}"
            : $"{entries.Count} 個の項目");

        _iconCts?.Cancel();
        _iconCts = new CancellationTokenSource();
        _ = LoadIconsAsync(searching ? entries.Where(e => e.Icon is null).ToList() : entries, _iconCts.Token);
        StartThumbs();
        ScheduleTileHeight();

        if (restoreView && selected is not null)
        {
            foreach (var entry in entries.Where(e => selected.Contains(e.FullPath)))
                FileList.SelectedItems.Add(entry);
            // 行が作り直されるので、レイアウトが済んでから元の位置へ戻す
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                FileList.UpdateLayout();
                scroller?.ChangeView(null, offset, null, disableAnimation: true);
            });
        }
        if (picked.Count > 0)
            foreach (var entry in picked.Where(p => !FileList.SelectedItems.Contains(p)))
                FileList.SelectedItems.Add(entry);
        EndListSwap();
        if (picked.Count > 0)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                FileList.UpdateLayout();
                FileList.ScrollIntoView(picked[0]);
            });
        }
        if (hadFocus)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                // 名前の編集を始めたとき・ほかへ操作を移したときは、奪わない
                if (_windowClosed || _editing is not null || FocusIsIn(FileList) || FocusIsInTextBox() || FocusIsIn(FolderTree)) return;
                FileList.UpdateLayout();
                if (!FocusSelectedRow()) FileList.Focus(FocusState.Programmatic);
            });
        }
    }

    private static bool SameEntries(List<FileEntry> a, List<FileEntry> b)
        => a.Count == b.Count && a.Zip(b).All(p =>
            p.First.FullPath == p.Second.FullPath && p.First.Modified == p.Second.Modified && p.First.Size == p.Second.Size);

    private CancellationTokenSource? _iconCts;

    /// <summary>一覧の各行のアイコンを順次取得して反映する（フォルダを移動したら中断）。</summary>
    private static async Task LoadIconsAsync(List<FileEntry> entries, CancellationToken token)
    {
        // 大きなフォルダーで何万もの取得を一度に始めないよう、先頭（見える所）から少しずつ進める
        for (var i = 0; i < entries.Count; i += 64)
        {
            if (token.IsCancellationRequested) return;
            await Task.WhenAll(entries.Skip(i).Take(64).Select(async e =>
            {
                var icon = await IconService.GetAsync(e);
                if (!token.IsCancellationRequested && icon is not null) e.Icon = icon;
            }));
        }
    }

    private static List<FileEntry> LoadEntries(string path, SortOrder order, out string? error)
    {
        error = null;
        var list = new List<FileEntry>();
        if (IsPc(path)) return list;
        if (IsBookmarks(path)) return LoadBookmarkEntries(order, out error);
        try
        {
            foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                if (HiddenItems.IsSkipped(info.Attributes)) continue;
                var isDir = (info.Attributes & FileAttributes.Directory) != 0;
                list.Add(new FileEntry
                {
                    Name = info.Name,
                    FullPath = info.FullName,
                    IsDirectory = isDir,
                    IsHidden = (info.Attributes & FileAttributes.Hidden) != 0,
                    Modified = info.LastWriteTime,
                    Created = info.CreationTime,
                    Accessed = info.LastAccessTime,
                    Size = info is FileInfo fi ? fi.Length : 0,
                });
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            error = DescribeOpenError(ex, path);
        }

        FileSorter.Sort(list, order);
        return list;
    }

    private static string FolderName(string path)
    {
        if (IsBookmarks(path)) return "ブックマーク";
        var trimmed = path.TrimEnd('\\', '/');
        if (QuickNames.TryGetValue(trimmed, out var shellName)) return shellName; // クイックアクセスのフォルダーはシェルの表示名（デスクトップ など）
        var name = Path.GetFileName(trimmed);
        return name.Length > 0 ? name : path; // ドライブ直下は "D:\" のまま
    }

    /// <summary>クイックアクセスのフォルダー（パス → シェルの表示名。「Desktop」が「デスクトップ」になる）。ツリーを作るときに埋める。</summary>
    private static readonly Dictionary<string, string> QuickNames = new(StringComparer.OrdinalIgnoreCase);

    // ---- ファイル一覧 ----

    private void FileList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        CancelPendingRename();
        if (IsInsideTextBox(e.OriginalSource)) return; // 名前の編集中のダブルクリック（単語選択）では開かない
        if (OpenLocationAt(e.GetPosition(Root))) return; // 検索結果の薄い文字（場所）なら、その場所を新しいタブで開く
        if (FileList.SelectedItem is FileEntry entry) OpenEntry(entry);
    }

    /// <summary>フォルダーならそこへ移動、ファイルなら関連付けられたアプリで開く。</summary>
    private void OpenEntry(FileEntry entry)
    {
        if (entry.IsDirectory)
        {
            Navigate(entry.FullPath);
            return;
        }
        if (CurrentState is { } cs && IsBookmarks(cs.Path) && VideoExtensions.Contains(Path.GetExtension(entry.FullPath)))
        {
            // ブックマーク一覧では、動画はプレビューで続きから再生する（外部アプリでは開かない）
            if (PreviewToggle.IsChecked != true) PreviewToggle.IsChecked = true;
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(entry.FullPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText.Text = $"開けません: {ex.Message}";
        }
    }

    private const double MinTreeWidth = 120;

    private void TreeResizer_Dragged(double delta)
    {
        var max = Math.Max(MinTreeWidth, Root.ActualWidth - 400); // 一覧に最低限の幅を残す
        var width = Math.Clamp(TreeColumn.ActualWidth + delta, MinTreeWidth, max);
        TreeColumn.Width = new GridLength(width);
        AutoFitPreview();
    }

    private bool _swappingList;

    private void EndListSwap()
    {
        _swappingList = false;
        UpdatePreview();
        UpdatePreviewNavButtons();
    }

    private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_swappingList) UpdatePreview();
        RefreshSelectionStatus();
    }

    // ---- ステータスバーの選択情報（「N 個の項目　M 個の項目を選択　合計サイズ」）----
    // 基本の文言（項目数）に、選択があれば選択数と、選択したファイルの合計サイズを足す。
    // 「…しています」などの一時的なメッセージを出している間は上書きしない（_statusShown と違うとき）。

    private string _statusBase = "";
    private string _statusShown = "";

    private void SetStatusBase(string text)
    {
        _statusBase = text;
        ApplyStatus();
    }

    private void RefreshSelectionStatus()
    {
        if (StatusText.Text != _statusShown) return; // 一時的なメッセージが出ている
        ApplyStatus();
    }

    private void ApplyStatus()
    {
        var text = _statusBase;
        var selected = FileList.SelectedItems.OfType<FileEntry>().ToList();
        if (selected.Count > 0)
        {
            text += $"　{selected.Count} 個の項目を選択";
            if (selected.Any(x => !x.IsDirectory)) text += $"　{FileEntry.FormatSize(selected.Where(x => !x.IsDirectory).Sum(x => x.Size))}";
        }
        _statusShown = text;
        StatusText.Text = text;
    }

    // ---- フォルダツリー ----

    private void BuildFolderTree()
    {
        string[] quick =
        [
            HomePath,
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(HomePath, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        ];
        foreach (var p in quick.Where(Directory.Exists))
        {
            var shellName = IconService.DisplayName(p);
            if (!string.IsNullOrEmpty(shellName)) QuickNames[p.TrimEnd('\\', '/')] = shellName;
            FolderTree.RootNodes.Add(NewNode(FolderName(p), p, special: true));
        }

        // ブックマークは「PC」の上（PC は展開すると長いので、下だと見つけにくい）
        _bookmarksNode = NewNode("ブックマーク", BookmarksPath, special: true);
        _bookmarksNode.HasUnrealizedChildren = false;
        FolderTree.RootNodes.Add(_bookmarksNode);

        // 「PC」のルートと、その下のドライブ（エクスプローラーと同じ。表示名は「ローカル ディスク (C:)」のようにボリューム名つき）
        _pcNode = NewNode("PC", PcPath, special: true);
        _pcNode.HasUnrealizedChildren = false;
        foreach (var drive in DriveInfo.GetDrives())
            _pcNode.Children.Add(NewNode(IconService.DisplayName(drive.Name) ?? drive.Name, drive.Name, special: true));
        _pcNode.IsExpanded = true;
        FolderTree.RootNodes.Add(_pcNode);
    }

    private TreeViewNode? _pcNode;
    private TreeViewNode? _bookmarksNode;

    private static TreeViewNode NewNode(string name, string path, bool special = false, bool hidden = false)
    {
        var item = new TreeItem(name, path, special) { IsHidden = hidden };
        _ = item.LoadIconAsync();
        return new TreeViewNode { Content = item, HasUnrealizedChildren = true };
    }

    private void FolderTree_Expanding(TreeView sender, TreeViewExpandingEventArgs args)
    {
        SyncChildren(args.Node); // 閉じている間の増減を反映する
        EnsureChildren(args.Node);
    }

    private TreeViewNode? _lastTreeSelected;

    private void FolderTree_SelectionChanged(TreeView sender, TreeViewSelectionChangedEventArgs args)
    {
        if (FolderTree.SelectedNode is { } n) _lastTreeSelected = n;
    }

    /// <summary>コードでツリーの選択を外す（折りたたみで外れたのと区別するため、覚えている選択も捨てる）。</summary>
    private void ClearTreeSelection() { FolderTree.SelectedNode = null; _lastTreeSelected = null; }

    /// <summary>選択中のノードの親（祖先）を折りたたむと、選択が外れてしまうので、折りたたんだノードを選択する（エクスプローラーと同じ。フォルダーは移動しない）。</summary>
    private void FolderTree_Collapsed(TreeView sender, TreeViewCollapsedEventArgs args)
    {
        // 折りたたむと TreeView は選択を外す（この時点で SelectedNode は null のことがある）ので、直前に選んでいたノードを覚えておいて使う
        for (var n = (FolderTree.SelectedNode ?? _lastTreeSelected)?.Parent; n is not null; n = n.Parent)
            if (n == args.Node) { FolderTree.SelectedNode = _lastTreeSelected = args.Node; return; }
    }

    /// <summary>ノードの子（フォルダー）をまだ作っていなければ作る。</summary>
    private static void EnsureChildren(TreeViewNode node)
    {
        if (!node.HasUnrealizedChildren || node.Content is not TreeItem item) return;
        node.HasUnrealizedChildren = false;
        item.ChildStamp = FolderStamp(item.Path);
        // 開けないフォルダーは子なしとして扱う
        foreach (var (name, path, hidden) in SubFolders(item.Path) ?? [])
            node.Children.Add(NewNode(name, path, hidden: hidden));
    }

    /// <summary>
    /// 現在のフォルダーに対応するツリーのノードを選択する（親は展開する）。
    /// 一番長く一致するルート（クイックアクセスかドライブ）から辿る。見つからなければ選択を外す。
    /// </summary>
    private void SyncTree(string path)
    {
        if (IsBookmarks(path) && _bookmarksNode is not null)
        {
            FolderTree.SelectedNode = _bookmarksNode;
            return;
        }
        if (IsPc(path) && _pcNode is not null)
        {
            FolderTree.SelectedNode = _pcNode;
            BringTreeNodeIntoView(_pcNode, 5);
            return;
        }

        var target = path.TrimEnd('\\', '/');
        TreeViewNode? node = null;
        var best = -1;
        // 候補は、クイックアクセスの各フォルダーと、「PC」の下のドライブ
        var candidates = FolderTree.RootNodes.Where(n => n != _pcNode && n != _bookmarksNode).Concat(_pcNode?.Children ?? []);
        foreach (var root in candidates)
        {
            var rootPath = (root.Content as TreeItem)?.Path.TrimEnd('\\', '/') ?? "";
            if (IsSameOrUnder(target, rootPath) && rootPath.Length > best)
            {
                node = root;
                best = rootPath.Length;
            }
        }
        if (node is null)
        {
            ClearTreeSelection();
            return;
        }

        if (_pcNode is not null && _pcNode.Children.Contains(node)) _pcNode.IsExpanded = true;

        // ルートから目的のフォルダーまで、子を順に辿る
        while (!string.Equals((node.Content as TreeItem)?.Path.TrimEnd('\\', '/'), target, StringComparison.OrdinalIgnoreCase))
        {
            EnsureChildren(node);
            TreeViewNode? FindNext() => node.Children.FirstOrDefault(c =>
                IsSameOrUnder(target, (c.Content as TreeItem)?.Path.TrimEnd('\\', '/') ?? ""));
            var next = FindNext();
            if (next is null) { SyncChildren(node, force: true); next = FindNext(); } // できたばかりのフォルダー
            if (next is null) { ClearTreeSelection(); return; }
            node.IsExpanded = true;
            node = next;
        }

        FolderTree.SelectedNode = node;
        // 展開した直後はまだ画面の部品がない（仮想化もされる）ので、作られるまで少し待ちながら見える位置へスクロールする
        BringTreeNodeIntoView(node, 5);
    }

    private static double TreeRowHeight => AppFont.Current?.TreeRowHeight ?? 32;

    /// <summary>
    /// ツリーを、選択したノードが見える位置までスクロールする。
    /// 仮想化のため ContainerFromNode は当てにならないので、表示中の行の並びから位置を計算する。
    /// </summary>
    private void BringTreeNodeIntoView(TreeViewNode node, int retries)
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_windowClosed || FolderTree.SelectedNode != node) return; // 閉じた後／その後に別のフォルダーへ移った
            FolderTree.UpdateLayout();
            var scroller = FindDescendant<ScrollViewer>(FolderTree);
            if (scroller is null || scroller.ViewportHeight <= 0)
            {
                if (retries > 0) BringTreeNodeIntoView(node, retries - 1);
                return;
            }

            var index = 0;
            if (!CountRowsBefore(FolderTree.RootNodes, node, ref index)) return;
            var top = index * TreeRowHeight;
            if (top >= scroller.VerticalOffset && top + TreeRowHeight <= scroller.VerticalOffset + scroller.ViewportHeight)
                return; // すでに見えている
            var offset = Math.Max(0, top - (scroller.ViewportHeight - TreeRowHeight) / 2); // だいたい中央に置く
            scroller.ChangeView(null, offset, null, disableAnimation: true);
        });
    }

    /// <summary>画面に並ぶ順（展開中の子を含む）で、target より前にある行数を数える。見つかれば true。</summary>
    private static bool CountRowsBefore(IList<TreeViewNode> nodes, TreeViewNode target, ref int count)
    {
        foreach (var n in nodes)
        {
            if (n == target) return true;
            count++;
            if (n.IsExpanded && CountRowsBefore(n.Children, target, ref count)) return true;
        }
        return false;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T t) return t;
            if (FindDescendant<T>(child) is { } found) return found;
        }
        return null;
    }

    private static bool IsSameOrUnder(string path, string folder)
        => path.Equals(folder, StringComparison.OrdinalIgnoreCase)
           || path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);

    private void FolderTree_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        var item = (args.InvokedItem as TreeViewNode)?.Content as TreeItem ?? args.InvokedItem as TreeItem;
        if (item is not null) Navigate(item.Path);
    }

    // ---- プレビューペイン ----

    private bool _applyingTabViewer;   // タブの切り替えでボタンを合わせている間は、タブの状態へ書き戻さない

    private void PreviewToggle_Changed(object sender, RoutedEventArgs e)
    {
        var on = PreviewToggle.IsChecked == true;
        if (!_applyingTabViewer && CurrentState is { } tab) { tab.ViewerMode = on; ScheduleSave(); }
        ApplyViewerMode(on);
        ApplyPreviewLayout();
        UpdatePreview();
        if (on) KeepSelectionVisible();
    }
}
