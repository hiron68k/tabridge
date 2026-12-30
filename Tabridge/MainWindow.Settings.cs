using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Tabridge;

// 設定画面: ステータスバーの歯車ボタン／Ctrl+, で出す、別ウィンドウ（移動・サイズ変更ができる）。
// 今ある項目: 動画のシーク秒数・ホイール・自動再生・フィルムの柄、重複タブの禁止、ビューアモードの表示形式、操作キー（動画: シーク戻る／進む・コマ戻し／コマ送り、回転・反転: 5つ）。値は AppSettings に保存。
// キーは1キー、または Ctrl／Shift／Alt／Win との組み合わせ（値は VirtualKey ＋ 修飾キーのビット。下の ModCtrl など）。同じキーを2つの操作に割り当てる／予約キー（Space/Enter/Delete/F2/F4/F5/Backspace/矢印 や、Ctrl+C などアプリの既存のショートカット）にすると
// 警告を出して項目を赤くし、解消するまで OK を押せない。回転・反転のキーは「解除」（未設定）にできる。
public sealed partial class MainWindow
{
    internal const int DefaultSeekSeconds = 10;

    // 操作キーの値 = VirtualKey（下位16ビット）＋ 修飾キーのビット
    internal const int ModCtrl = 0x10000, ModShift = 0x20000, ModAlt = 0x40000, ModWin = 0x80000;
    internal static int Combo(int vk, bool ctrl, bool shift, bool alt, bool win)
        => vk | (ctrl ? ModCtrl : 0) | (shift ? ModShift : 0) | (alt ? ModAlt : 0) | (win ? ModWin : 0);

    /// <summary>設定画面で割り当てられる操作。順番がダイアログの並び。Default=0 は未設定。</summary>
    private sealed record KeyAction(string Id, string Group, string Label, int Default, bool CanClear);

    private static readonly KeyAction[] KeyActions =
    [
        new("seekBack", "動画", "シーク 小（戻る）", (int)VirtualKey.PageUp, false),
        new("seekForward", "動画", "シーク 小（進む）", (int)VirtualKey.PageDown, false),
        new("seekBackM", "動画", "シーク 中（戻る）", (int)VirtualKey.PageUp | ModShift, true),
        new("seekForwardM", "動画", "シーク 中（進む）", (int)VirtualKey.PageDown | ModShift, true),
        new("seekBackL", "動画", "シーク 大（戻る）", (int)VirtualKey.PageUp | ModCtrl, true),
        new("seekForwardL", "動画", "シーク 大（進む）", (int)VirtualKey.PageDown | ModCtrl, true),
        new("frameBack", "動画", "コマ戻し", 188, false),
        new("frameForward", "動画", "コマ送り", 190, false),
        new("saveFrame", "動画", "今のフレームを画像で保存", 0, true),
        new("rotCw", "回転・反転（画像・動画）", "時計回りに90度", 0, true),
        new("rotCcw", "回転・反転（画像・動画）", "反時計回りに90度", 0, true),
        new("rot180", "回転・反転（画像・動画）", "180度回転", 0, true),
        new("flipH", "回転・反転（画像・動画）", "左右反転", 0, true),
        new("flipV", "回転・反転（画像・動画）", "上下反転", 0, true),
    ];

    private static readonly int[] MaxSeek = [99, 999, 999];   // 小は操作パネルの幅に収まるよう2桁まで
    private static readonly string[] SeekLevelNames = ["小", "中", "大"];

    private readonly int[] _keys = KeyActions.Select(a => a.Default).ToArray();   // KeyActions と同じ順。0=未設定

    private int KeyOf(string id) => _keys[Array.FindIndex(KeyActions, a => a.Id == id)];

    // 設定画面は別ウィンドウ（移動・サイズ変更ができる。ウィンドウが小さくても、全項目を見られる）
    private Window? _settingsDialog;
    private Button? _settingsOk;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    private Action<int, int>? _testSetKey;   // テスト用: ダイアログで項目 i にキー vk を割り当てた扱いにする
    private Func<string>? _testWarning;
    private TextBox? _testStartBox;

    private ListView? _testNav;

    // ---- 新しい作業グループの最初のフォルダー（空＝ホーム） ----
    private string _groupStart = "";

    /// <summary>新しいグループに最初に開くフォルダー。設定が空・存在しないときはホーム。</summary>
    private string GroupStartPath() => IsPc(_groupStart) ? PcPath : _groupStart.Length > 0 && Directory.Exists(_groupStart) ? _groupStart : HomePath;

    /// <summary>設定の反映（設定画面・テスト共通）。空はホーム。存在しないフォルダーはエラーの文言を返す。</summary>
    internal string? ApplyGroupStart(string path)
    {
        path = path.Trim().Trim('"');
        if (path.Length > 0 && (IsPc(path) || path == "このPC")) path = PcPath;   // 仮想の「PC」（ドライブ一覧）も指定できる
        else if (path.Length > 0)
        {
            if (!Directory.Exists(path)) return $"フォルダーが見つかりません: {path}";
            path = Path.GetFullPath(path);
        }
        _groupStart = path;
        ScheduleSave();
        return null;
    }

    // ---- 好みが分かれる動き ----
    internal const int VideoWheelSeek = 0, VideoWheelVolume = 1, VideoWheelZoom = 2;
    private int _videoWheel;
    private bool _videoAutoPlay = true;
    private bool _noDuplicateTabs = true;
    private int _viewerStart;   // ビューアモードの最初の表示（0=大、1=中、2=詳細）

    /// <summary>好みの動きの反映（設定画面・テスト共通）。</summary>
    internal void ApplyBehavior(int wheel, bool autoPlay, bool noDuplicateTabs, bool film)
    {
        _videoWheel = Math.Clamp(wheel, VideoWheelSeek, VideoWheelZoom);
        _videoAutoPlay = autoPlay;
        _noDuplicateTabs = noDuplicateTabs;
        if (FileEntry.ShowFilm != film)
        {
            FileEntry.ShowFilm = film;
            RefreshKeepingView(onlyIfChanged: false);   // 柄は行を作るときに決まるので、一覧を作り直す
        }
        ScheduleSave();
    }

    /// <summary>隠し属性の項目の表示の切り替え（一覧・ツリー・検索を読み直す）。</summary>
    internal void ApplyShowHidden(bool show)
    {
        if (HiddenItems.Show == show) return;
        HiddenItems.Show = show;
        if (_searchText.Length > 0) Refresh();
        else RefreshKeepingView(onlyIfChanged: false);
        ReloadTree();
        ScheduleSave();
    }

    /// <summary>全部の作業グループのフォルダータブ。</summary>
    private IEnumerable<TabViewItem> AllFolderTabs()
        => FolderTabs.TabItems.OfType<TabViewItem>()
            .Concat(GroupTabs.TabItems.OfType<TabViewItem>()
                .Where(g => !ReferenceEquals(g, GroupTabs.SelectedItem))
                .SelectMany(g => ((WorkGroup)g.Tag).Tabs));

    /// <summary>ビューアモードの表示形式の設定。変えたときだけ反映する（変えなければ、タブで選んだ表示はそのまま）。</summary>
    internal void ApplyViewerStart(int index)
    {
        index = Math.Clamp(index, 0, 2);
        if (index == _viewerStart) return;
        _viewerStart = index;
        foreach (var t in AllFolderTabs()) ((FolderTabState)t.Tag).ViewerView = null; // 全タブを設定の表示に合わせる
        if (_viewerMode)
        {
            SelectViewIndex(index);
            ViewerSizeChanged();
        }
        ScheduleSave();
    }

    private void InitSettings()
    {
        _viewerStart = Math.Clamp(_settings.ViewerStartView, 0, 2);
        _videoWheel = Math.Clamp(_settings.VideoWheel, VideoWheelSeek, VideoWheelZoom);
        _videoAutoPlay = _settings.VideoAutoPlay;
        _noDuplicateTabs = _settings.NoDuplicateTabs;
        FileEntry.ShowFilm = _settings.VideoFilm;
        HiddenItems.Show = _settings.ShowHidden;
        _groupStart = _settings.GroupStartFolder ?? "";
        _seekSecs[0] = Math.Clamp(_settings.SeekSeconds, 1, MaxSeek[0]);
        _seekSecs[1] = Math.Clamp(_settings.SeekSecondsMid, 1, MaxSeek[1]);
        _seekSecs[2] = Math.Clamp(_settings.SeekSecondsLarge, 1, MaxSeek[2]);
        for (var i = 0; i < KeyActions.Length; i++)
            if (_settings.Keys.TryGetValue(KeyActions[i].Id, out var vk) && vk >= 0) _keys[i] = vk;
        ApplySeekLabels();
    }

    private void SaveSettingsFields()
    {
        _settings.ViewerStartView = _viewerStart;
        _settings.VideoWheel = _videoWheel;
        _settings.VideoAutoPlay = _videoAutoPlay;
        _settings.NoDuplicateTabs = _noDuplicateTabs;
        _settings.VideoFilm = FileEntry.ShowFilm;
        _settings.ShowHidden = HiddenItems.Show;
        _settings.SeekSeconds = _seekSecs[0];
        _settings.GroupStartFolder = _groupStart;
        _settings.SeekSecondsMid = _seekSecs[1];
        _settings.SeekSecondsLarge = _seekSecs[2];
        _settings.Keys = KeyActions.Select((a, i) => (a.Id, _keys[i])).ToDictionary(x => x.Id, x => x.Item2);
    }

    /// <summary>シーク・回転のボタン／メニューの文言とツールチップを、今の秒数・キーに合わせる。</summary>
    private void ApplySeekLabels()
    {
        string Tip(string text, string id) => KeyOf(id) == 0 ? text : $"{text}（{KeyName(KeyOf(id))}）";
        (Button Back, Button Fwd, string BackId, string FwdId)[] seeks =
        [
            (PreviewSeekBackButton, PreviewSeekForwardButton, "seekBack", "seekForward"),
            (PreviewSeekBackMidButton, PreviewSeekForwardMidButton, "seekBackM", "seekForwardM"),
            (PreviewSeekBackLargeButton, PreviewSeekForwardLargeButton, "seekBackL", "seekForwardL"),
        ];
        for (var i = 0; i < seeks.Length; i++)
        {
            var s = _seekSecs[i];
            seeks[i].Back.Content = $"<< {s}秒";
            seeks[i].Fwd.Content = $"{s}秒 >>";
            ToolTipService.SetToolTip(seeks[i].Back, Tip($"{s}秒戻る", seeks[i].BackId));
            ToolTipService.SetToolTip(seeks[i].Fwd, Tip($"{s}秒進む", seeks[i].FwdId));
        }
        ToolTipService.SetToolTip(PreviewFrameBackButton, Tip("1コマ戻る", "frameBack"));
        ToolTipService.SetToolTip(PreviewFrameForwardButton, Tip("1コマ進む", "frameForward"));
        // 回転メニューの右側にキーを出す
        var tags = new Dictionary<string, string> { ["cw"] = "rotCw", ["ccw"] = "rotCcw", ["180"] = "rot180", ["flipH"] = "flipH", ["flipV"] = "flipV" };
        foreach (var item in RotateMenu.Items.OfType<MenuFlyoutItem>())
            if (item.Tag is string tag && tags.TryGetValue(tag, out var id))
                item.KeyboardAcceleratorTextOverride = KeyOf(id) == 0 ? "" : KeyName(KeyOf(id));
    }

    /// <summary>キー入力に割り当てられた操作を実行する（動画・回転・反転）。該当しなければ false。</summary>
    private bool TryKeyAction(int combo)
    {
        var handled = TryKeyActionCore(combo);
        // 動画でショートカットキーを押したら、操作パネルを出す（マウスを動かしたときと同じ。止まって1秒で消える）
        if (handled && _videoMode) PreviewPointerActivity(forced: true);
        return handled;
    }

    private bool TryKeyActionCore(int combo)
    {
        if (combo == 0) return false;
        var index = Array.IndexOf(_keys, combo);
        if (index < 0) return false;
        var previewOn = PreviewPane.Visibility == Visibility.Visible;
        switch (KeyActions[index].Id)
        {
            case "seekBack" when _videoMode && previewOn: return SeekVideo(-1);
            case "seekForward" when _videoMode && previewOn: return SeekVideo(+1);
            case "seekBackM" when _videoMode && previewOn: return SeekVideo(-1, 1);
            case "seekForwardM" when _videoMode && previewOn: return SeekVideo(+1, 1);
            case "seekBackL" when _videoMode && previewOn: return SeekVideo(-1, 2);
            case "seekForwardL" when _videoMode && previewOn: return SeekVideo(+1, 2);
            case "frameBack" when _videoMode && previewOn: return StepFrame(-1);
            case "frameForward" when _videoMode && previewOn: return StepFrame(+1);
            case "saveFrame" when _videoMode && previewOn: Track(SaveFrameAsync()); return true;
            case "rotCw" when RotatableShown(): RotateOp("cw"); return true;
            case "rotCcw" when RotatableShown(): RotateOp("ccw"); return true;
            case "rot180" when RotatableShown(): RotateOp("180"); return true;
            case "flipH" when RotatableShown(): RotateOp("flipH"); return true;
            case "flipV" when RotatableShown(): RotateOp("flipV"); return true;
        }
        return false;
    }

    /// <summary>回転・反転できるもの（画像か動画）がプレビューに出ているか。</summary>
    private bool RotatableShown()
        => PreviewPane.Visibility == Visibility.Visible && (_videoMode || PreviewImage.Visibility == Visibility.Visible);

    internal static string KeyName(int combo)
    {
        var mods = (combo & ModCtrl) != 0 ? "Ctrl+" : "";
        if ((combo & ModShift) != 0) mods += "Shift+";
        if ((combo & ModAlt) != 0) mods += "Alt+";
        if ((combo & ModWin) != 0) mods += "Win+";
        return mods + BaseKeyName(combo & 0xFFFF);
    }

    private static string BaseKeyName(int vk) => vk switch
    {
        188 => ",",
        190 => ".",
        187 => "=",
        189 => "-",
        191 => "/",
        186 => ";",
        222 => "'",
        219 => "[",
        221 => "]",
        220 => "\\",
        192 => "`",
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        _ => ((VirtualKey)vk).ToString(),
    };

    /// <summary>アプリの既存のショートカットやシステムの操作と重なる組み合わせ（Ctrl+C など）。修飾キーだけの入力も含む。</summary>
    private static bool IsReservedKey(int combo)
    {
        var vk = combo & 0xFFFF;
        var mods = combo & 0xF0000;
        if ((VirtualKey)vk is VirtualKey.Shift or VirtualKey.Control or VirtualKey.Menu or VirtualKey.LeftWindows or VirtualKey.RightWindows) return true;
        if (mods == 0) return IsReservedPlainKey(vk);
        if (mods == ModCtrl) return vk is 'C' or 'X' or 'V' or 'Z' or 'Y' or 'T' or 'W' or 'D' or 'L' or 'F' or 'E' or 'R' or 188 or 187 or 189 or 0x30 or 0x60 or 0x6B or 0x6D or (int)VirtualKey.Tab;
        if (mods == (ModCtrl | ModShift)) return vk is 'Z' or (int)VirtualKey.Tab;
        if (mods == ModAlt) return (VirtualKey)vk is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.F4 or VirtualKey.Tab or VirtualKey.Enter or VirtualKey.Space;
        return false;
    }

    private static bool IsReservedPlainKey(int vk)
        => (VirtualKey)vk is VirtualKey.Space or VirtualKey.Escape or VirtualKey.Enter or VirtualKey.Tab or VirtualKey.Delete
            or VirtualKey.Back or VirtualKey.F2 or VirtualKey.F4 or VirtualKey.F5 or VirtualKey.Shift or VirtualKey.Control
            or VirtualKey.Menu or VirtualKey.LeftWindows or VirtualKey.RightWindows or VirtualKey.Left or VirtualKey.Right
            or VirtualKey.Up or VirtualKey.Down;

    /// <summary>設定を検証して反映する。問題があれば理由を返し、何も変えない。keys は KeyActions と同じ順（0=未設定）。</summary>
    internal string? ApplyKeySettings(int[] seconds, int[] keys)
    {
        for (var i = 0; i < 3; i++)
            if (seconds[i] < 1 || seconds[i] > MaxSeek[i]) return $"シーク秒数（{SeekLevelNames[i]}）は 1〜{MaxSeek[i]} で指定してください";
        if (keys.Length != KeyActions.Length) return "キーの数が合いません";
        foreach (var k in keys)
            if (k != 0 && IsReservedKey(k)) return $"「{KeyName(k)}」は他の操作に使われているため割り当てられません";
        for (var i = 0; i < keys.Length; i++)
            if (keys[i] == 0 && !KeyActions[i].CanClear) return $"「{KeyActions[i].Label}」のキーは解除できません";
        var assigned = keys.Where(k => k != 0).ToList();
        if (assigned.Distinct().Count() != assigned.Count) return "同じキーを複数の操作に割り当てることはできません";
        seconds.CopyTo(_seekSecs, 0);
        keys.CopyTo(_keys, 0);
        ApplySeekLabels();
        ScheduleSave();
        return null;
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => _ = ShowSettingsAsync();

    private async Task ShowSettingsAsync()
    {
        if (_settingsDialog is not null || _confirmDialog is not null) return;

        // シークの秒数（小・中・大）
        var secBoxes = Enumerable.Range(0, 3).Select(i => new NumberBox
        {
            Minimum = 1, Maximum = MaxSeek[i], Value = _seekSecs[i], SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, Width = 100,
            HorizontalAlignment = HorizontalAlignment.Left,
        }).ToArray();
        var secRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        for (var i = 0; i < 3; i++)
            secRow.Children.Add(new StackPanel { Spacing = 4, Children = { new TextBlock { Text = SeekLevelNames[i] + "（秒）" }, secBoxes[i] } });
        var keys = (int[])_keys.Clone();
        var n = keys.Length;
        var buttons = new Button[n];
        var capturing = -1;
        var red = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = red };
        var ok = new Button { Content = "OK", MinWidth = 120, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        // 秒数ボックスの中の「×」（クリア）ボタンは使わないので、表示されないようにする
        foreach (var box in secBoxes)
        {
            var b = box;
            b.Loaded += (_, _) =>
            {
                if (FindDescendant<TextBox>(b) is { } tb && FindNamed<Button>(tb, "DeleteButton") is { } del)
                { del.Width = 0; del.Opacity = 0; del.IsHitTestVisible = false; }
            };
        }
        const string SupportUrl = "https://hironsoft.booth.pm";
        const string IssuesUrl = "https://github.com/hiron68k/tabridge/issues";
        const string FormUrl = "https://docs.google.com/forms/d/e/1FAIpQLSeRZERyXyUFGmFXZCIlkYOxM4vkYN90sFR1-9mZoKWLGrsvRw/viewform";
        string Show(int vk) => vk == 0 ? "（未設定）" : KeyName(vk);

        // カテゴリ（左のリストで選ぶ）。ページ＝カテゴリごとの項目
        string[] pageNames = ["動画", "ショートカットキー", "作業グループ", "タブ", "ビューア", "表示", "情報"];
        var nav = new ListView { SelectionMode = ListViewSelectionMode.Single };
        foreach (var name in pageNames) nav.Items.Add(new TextBlock { Text = name, Padding = new Thickness(4, 6, 4, 6) });
        var pages = pageNames.Select(t =>
        {
            var p = new StackPanel { Spacing = 8, MinWidth = 380 };
            p.Children.Add(new TextBlock { Text = t, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
            return p;
        }).ToArray();
        var pageOf = new int[n];   // 操作キー i が載っているページ（すべてショートカットキー）
        pages[0].Children.Add(new TextBlock { Text = "シークの秒数（小・中・大）", Opacity = 0.8 });
        pages[0].Children.Add(secRow);
        var wheelBox = new ComboBox { ItemsSource = new[] { "シーク", "音量", "拡大縮小" }, SelectedIndex = _videoWheel, Width = 160 };
        pages[0].Children.Add(new TextBlock { Text = "動画の上のホイール（Ctrl＋ホイールはいつも拡大縮小）", Opacity = 0.8, Margin = new Thickness(0, 14, 0, 0), TextWrapping = TextWrapping.Wrap });
        pages[0].Children.Add(wheelBox);
        var autoPlayBox = new CheckBox { Content = "動画を選んだら自動で再生する", IsChecked = _videoAutoPlay, Margin = new Thickness(0, 8, 0, 0) };
        pages[0].Children.Add(autoPlayBox);
        var filmBox = new CheckBox { Content = "アイコン表示の動画にフィルムの柄を出す", IsChecked = FileEntry.ShowFilm };
        pages[0].Children.Add(filmBox);
        var viewerBox = new ComboBox { ItemsSource = new[] { "アイコン: 大", "アイコン: 中", "詳細" }, SelectedIndex = _viewerStart, Width = 160 };
        var positionBox = new ComboBox { ItemsSource = new[] { "右", "下" }, SelectedIndex = _previewBottom ? 1 : 0, Width = 160 };
        pages[4].Children.Add(new TextBlock { Text = "プレビューの位置", Opacity = 0.8 });
        pages[4].Children.Add(positionBox);
        pages[4].Children.Add(new TextBlock { Text = "ビューアモードの表示形式", Opacity = 0.8, Margin = new Thickness(0, 14, 0, 0) });
        pages[4].Children.Add(viewerBox);
        pages[4].Children.Add(new TextBlock { Text = "起動してビューアモードにしたときの表示です。ステータスバーのボタンで切り替えた表示は、アプリを閉じるまで残ります。", Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
        var hiddenBox = new CheckBox { Content = "隠しファイル・フォルダーを表示する", IsChecked = HiddenItems.Show };
        pages[5].Children.Add(hiddenBox);
        pages[5].Children.Add(new TextBlock { Text = "隠し属性の項目は、アイコンを薄くして表示します。Windows が保護しているファイル（隠し属性とシステム属性の両方が付くもの）は表示しません。", Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
        var noDupBox = new CheckBox { Content = "同一グループ内で重複タブを禁止する", IsChecked = _noDuplicateTabs };
        pages[3].Children.Add(noDupBox);
        pages[3].Children.Add(new TextBlock { Text = "中クリックとピン留めタブからの移動で、すでに開いているフォルダーは、そのタブへ切り替えます。「＋」（Ctrl+T）や、タブの中でのフォルダー移動には適用されません。", Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
        var panel = pages[1];
        panel.Children.Add(new TextBlock { Text = "ボタンを押してから、割り当てたいキーを押す（Ctrl／Shift／Alt／Win との組み合わせも可）", Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
        var group = "";
        for (var i = 0; i < n; i++)
        {
            var index = i;
            var action = KeyActions[i];
            if (action.Group != group)
            {
                group = action.Group;
                panel.Children.Add(new TextBlock { Text = group, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
            }
            pageOf[i] = 1;
            var button = new Button { MinWidth = 140, HorizontalContentAlignment = HorizontalAlignment.Left, Content = Show(keys[i]) };
            buttons[i] = button;
            button.Click += (_, _) =>
            {
                if (capturing >= 0) buttons[capturing].Content = Show(keys[capturing]);
                capturing = index;
                button.Content = "キーを押してください…";
            };
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = action.Label, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(button, 1);
            row.Children.Add(button);
            if (action.CanClear)
            {
                var clear = new Button { Content = "解除", Padding = new Thickness(10, 4, 10, 4) };
                clear.Click += (_, _) => SetKey(index, 0);
                Grid.SetColumn(clear, 2);
                row.Children.Add(clear);
            }
            panel.Children.Add(row);
        }
        // 作業グループ: 新しく作ったグループの最初のフォルダー
        pages[2].Children.Add(new TextBlock { Text = "新しいグループで最初に開くフォルダー（空欄＝ホーム）", Opacity = 0.8 });
        var startBox = new TextBox { Text = _groupStart, PlaceholderText = HomePath, Width = 260 };
        var pick = new Button { Content = "参照…", Padding = new Thickness(10, 4, 10, 4) };
        var pickPc = new Button { Content = "PC", Padding = new Thickness(10, 4, 10, 4) };
        ToolTipService.SetToolTip(pickPc, "ドライブの一覧（PC）を最初に開く");
        pickPc.Click += (_, _) => startBox.Text = PcPath;
        var startRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { startBox, pick, pickPc } };
        pages[2].Children.Add(startRow);
        pick.Click += async (_, _) =>
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(AppWindow.Id);
            if (Directory.Exists(startBox.Text.Trim())) picker.SuggestedStartFolder = startBox.Text.Trim();
            var r = await picker.PickSingleFolderAsync();
            if (r is not null) startBox.Text = r.Path;
        };
        _testStartBox = startBox;
        pages[6].Children.Add(new TextBlock { Text = "バージョン", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        pages[6].Children.Add(new TextBlock { Text = $"Tabridge Ver.{AppInfo.Version}", Opacity = 0.7, IsTextSelectionEnabled = true });
        pages[6].Children.Add(new TextBlock { Text = "© 2026 hironsoft", Opacity = 0.7 });
        pages[6].Children.Add(new TextBlock { Text = "不具合の報告", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 0) });
        pages[6].Children.Add(new TextBlock { Text = "次のどちらかで受け付けています。個人のファイル名やパスが写らないように注意してください。", Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
        pages[6].Children.Add(new HyperlinkButton { Content = "GitHub Issues（書いた内容は誰でも読めます）", NavigateUri = new Uri(IssuesUrl), Padding = new Thickness(0) });
        pages[6].Children.Add(new HyperlinkButton { Content = "Google フォーム（アカウントがなくても送れます）", NavigateUri = new Uri(FormUrl), Padding = new Thickness(0) });
        pages[6].Children.Add(new TextBlock { Text = "開発を応援する", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 0) });
        pages[6].Children.Add(new TextBlock { Text = "Tabridge は無料で使えます。応援していただける場合は、BOOTH のショップからお願いします。", Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
        pages[6].Children.Add(new HyperlinkButton { Content = SupportUrl, NavigateUri = new Uri(SupportUrl), Padding = new Thickness(0) });

        // 画面: 上に項目（ここだけスクロール）、その下に警告文、いちばん下に OK／キャンセル（警告文とボタンは常に見える）
        var cancel = new Button { Content = "キャンセル", MinWidth = 120 };
        _settingsOk = ok;
        var buttonRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } };
        var root = new Grid { Padding = new Thickness(16, 16, 24, 20), RowSpacing = 10, ColumnSpacing = 16 };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var scroll = new ScrollViewer { Content = pages[0], VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 14, 0) };
        // 左: カテゴリの一覧（警告のあるカテゴリには ⚠ を付けて赤くする）
        nav.SelectionChanged += (_, _) =>
        {
            if (nav.SelectedIndex < 0) return;
            scroll.Content = pages[nav.SelectedIndex];
            scroll.ChangeView(0, 0, null, true);
        };
        nav.SelectedIndex = 0;
        _testNav = nav;
        Grid.SetRow(nav, 0); Grid.SetColumn(scroll, 1);
        Grid.SetRow(message, 1); Grid.SetColumn(message, 1);
        Grid.SetRow(buttonRow, 2); Grid.SetColumn(buttonRow, 1);
        // カテゴリの一覧と右側の境界線（ほかの境界線と同じ、白／黒の約40%）。列の間（ColumnSpacing の真ん中）に縦に引く
        var dark = ((FrameworkElement)Content).ActualTheme != ElementTheme.Light;
        var divider = new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Width = 1, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, -8.5, 0),
            Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(dark ? Windows.UI.Color.FromArgb(0x66, 255, 255, 255) : Windows.UI.Color.FromArgb(0x66, 0, 0, 0)),
        };
        Grid.SetRowSpan(divider, 3);
        root.Children.Add(divider);
        root.Children.Add(nav); root.Children.Add(scroll); root.Children.Add(message); root.Children.Add(buttonRow);
        var win = new Window { Title = "設定", SystemBackdrop = new Microsoft.UI.Xaml.Media.MicaBackdrop(), Content = root };
        _settingsDialog = win;
        win.AppWindow.TitleBar.PreferredTheme = Microsoft.UI.Windowing.TitleBarTheme.UseDefaultAppMode; // 指定しないと、暗い画面でも上の帯だけ白い
        var closed = new TaskCompletionSource();
        win.Closed += (_, _) =>
        {
            // 持ち主（本体）を操作できるように戻してから手前へ出す。そのまま閉じると、本体が操作できない一瞬があって別のアプリが手前に来る
            var inFront = GetForegroundWindow() == WinRT.Interop.WindowNative.GetWindowHandle(win);
            if (win.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter modal) modal.IsModal = false;
            if (inFront) SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
            _settingsDialog = null; _settingsOk = null; closed.TrySetResult();
        };
        cancel.Click += (_, _) => win.Close();
        // 他の操作と重なるキー（重複・予約キー）は、警告を出して項目を赤くする。定義はできるが、警告が出ている間は OK を押せない
        void Validate()
        {
            var warnings = new List<string>();
            var pageBad = new bool[pageNames.Length];
            for (var i = 0; i < n; i++)
            {
                string? w = null;
                if (keys[i] != 0)
                {
                    if (IsReservedKey(keys[i])) w = $"「{KeyActions[i].Label}」の「{KeyName(keys[i])}」は他の操作に使われています";
                    else if (keys.Count(k => k == keys[i]) > 1) w = $"「{KeyName(keys[i])}」が「{string.Join("」「", Enumerable.Range(0, n).Where(j => keys[j] == keys[i]).Select(j => KeyActions[j].Label))}」で重なっています";
                }
                if (w is not null) pageBad[pageOf[i]] = true;
                if (w is not null) warnings.Add(w); // 重なっている項目はどれも赤くなる（文言は同じなので1つにまとめる）
                if (i != capturing)
                {
                    if (w is not null) buttons[i].Foreground = red; else buttons[i].ClearValue(Control.ForegroundProperty);
                }
            }
            for (var p = 0; p < pageNames.Length; p++)
            {
                var item = (TextBlock)nav.Items[p];
                item.Text = pageBad[p] ? pageNames[p] + "  ⚠" : pageNames[p];
                if (pageBad[p]) item.Foreground = red; else item.ClearValue(TextBlock.ForegroundProperty);
            }
            message.Text = string.Join("\n", warnings.Distinct());
            ok.IsEnabled = warnings.Count == 0;
        }
        void SetKey(int i, int vk)
        {
            keys[i] = vk;
            buttons[i].Content = Show(vk);
            if (capturing == i) capturing = -1;
            Validate();
        }
        _testSetKey = SetKey;
        _testWarning = () => message.Text;
        root.PreviewKeyDown += (_, e) =>
        {
            if (capturing < 0)
            {
                if (e.Key == VirtualKey.Escape) { e.Handled = true; win.Close(); }   // Esc＝キャンセル
                return;
            }
            e.Handled = true;
            var vk = (int)e.Key;
            if (e.Key == VirtualKey.Escape && !IsDown(VirtualKey.Control) && !IsDown(VirtualKey.Shift) && !IsDown(VirtualKey.Menu)) { buttons[capturing].Content = Show(keys[capturing]); capturing = -1; return; } // Esc は取り消し（割り当てられない）
            if (e.Key is VirtualKey.Shift or VirtualKey.Control or VirtualKey.Menu or VirtualKey.LeftWindows or VirtualKey.RightWindows) return; // 修飾キーだけでは決めない（押したままもう1つ押す）
            SetKey(capturing, Combo(vk, IsDown(VirtualKey.Control), IsDown(VirtualKey.Shift), IsDown(VirtualKey.Menu), IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows)));
        };
        // 開いた直後は秒数ボックスにフォーカスが当たって上下ボタンが出るので、左のカテゴリ一覧へ移す（既定のフォーカス設定に負けないよう、少し遅らせて2回）
        root.Loaded += (_, _) =>
        {
            void Focus() => nav.Focus(FocusState.Programmatic);   // 秒数ボックスに当たらないよう、左のカテゴリ一覧へ
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Focus);
            var t = DispatcherQueue.CreateTimer();
            t.Interval = TimeSpan.FromMilliseconds(150);
            t.IsRepeating = false;
            t.Tick += (_, _) => Focus();
            t.Start();
        };
        ok.Click += (_, _) =>
        {
            var error = ApplyKeySettings(secBoxes.Select((b, i) => (int)Math.Round(double.IsNaN(b.Value) ? _seekSecs[i] : b.Value)).ToArray(), keys);
            error ??= ApplyGroupStart(startBox.Text);
            if (error is not null) { message.Text = error; return; }
            ApplyBehavior(wheelBox.SelectedIndex, autoPlayBox.IsChecked == true, noDupBox.IsChecked == true, filmBox.IsChecked == true);
            ApplyViewerStart(viewerBox.SelectedIndex);
            ApplyPreviewPosition(positionBox.SelectedIndex == 1);
            ApplyShowHidden(hiddenBox.IsChecked == true);
            win.Close();
        };

        // 大きさと位置: 本体の中央、画面の作業領域に収まるように（本体が小さくても関係ない）。あとから動かす・広げることもできる
        var scale = Content.XamlRoot.RasterizationScale;
        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).WorkArea;
        var w = (int)Math.Min(760 * scale, area.Width - 40);
        var h = (int)Math.Min(800 * scale, area.Height - 40);
        var x = Math.Clamp(AppWindow.Position.X + (AppWindow.Size.Width - w) / 2, area.X, Math.Max(area.X, area.X + area.Width - w));
        var y = Math.Clamp(AppWindow.Position.Y + (AppWindow.Size.Height - h) / 2, area.Y, Math.Max(area.Y, area.Y + area.Height - h));
        win.AppWindow.Move(new Windows.Graphics.PointInt32(x, y));   // Move と Resize は分けて呼ぶ（MoveAndResize は倍率の違うモニターで縮む）
        win.AppWindow.Resize(new Windows.Graphics.SizeInt32(w, h));
        // 本体の子ウィンドウにして、設定を開いている間は本体を操作できないようにする
        SetWindowLongPtr(WinRT.Interop.WindowNative.GetWindowHandle(win), -8, WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (win.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p) { p.IsModal = true; p.IsMinimizable = false; }
        if (TestHost.Enabled) win.AppWindow.Show(false); else win.Activate();   // テストモードは前面に出さない
        await closed.Task;
    }

    // ---- テストモード用 ----

    internal object TestSettingsState() => new
    {
        open = _settingsDialog is not null,
        okEnabled = _settingsOk?.IsEnabled,
        page = _settingsDialog is null ? (int?)null : _testNav?.SelectedIndex,
        pages = _settingsDialog is null ? null : _testNav?.Items.OfType<TextBlock>().Select(t => t.Text).ToArray(),
        warning = _settingsDialog is null ? null : _testWarning?.Invoke(),
        seconds = _seekSecs,
        behavior = new { wheel = _videoWheel, autoPlay = _videoAutoPlay, noDuplicateTabs = _noDuplicateTabs, viewerStart = _viewerStart, previewBottom = _previewBottom, film = FileEntry.ShowFilm, showHidden = HiddenItems.Show },
        groupStart = new { value = _groupStart, effective = GroupStartPath(), box = _settingsDialog is null ? null : _testStartBox?.Text },
        keys = KeyActions.Select((a, i) => (a.Id, Name: _keys[i] == 0 ? "" : KeyName(_keys[i]))).ToDictionary(x => x.Id, x => x.Name),
        labels = new { back = PreviewSeekBackButton.Content, forward = PreviewSeekForwardButton.Content, backMid = PreviewSeekBackMidButton.Content, forwardLarge = PreviewSeekForwardLargeButton.Content, row2 = PreviewSeekRow2.Visibility.ToString(), row2W = PreviewSeekRow2.ActualWidth, row1W = PreviewSeekRow.ActualWidth, paneW = PreviewPane.ActualWidth },
        tips = new
        {
            back = ToolTipService.GetToolTip(PreviewSeekBackButton),
            backMid = ToolTipService.GetToolTip(PreviewSeekBackMidButton),
            forwardLarge = ToolTipService.GetToolTip(PreviewSeekForwardLargeButton),
            forward = ToolTipService.GetToolTip(PreviewSeekForwardButton),
            frameBack = ToolTipService.GetToolTip(PreviewFrameBackButton),
            frameForward = ToolTipService.GetToolTip(PreviewFrameForwardButton),
        },
        menuKeys = RotateMenu.Items.OfType<MenuFlyoutItem>().Select(m => $"{m.Tag}={m.KeyboardAcceleratorTextOverride}").ToArray(),
    };

    /// <summary>設定画面の OK と同じ処理。keys は「id=キー名」（"seekBack=PageUp" "rotCw=R" "rot180=" ＝未設定）。指定のないものは今のまま。</summary>
    internal string? TestApplySettings(int[] seconds, IEnumerable<string> assignments)
    {
        static int Base(string name) => name switch
        {
            "," => 188, "." => 190, "=" => 187, "-" => 189, "/" => 191, ";" => 186,
            { Length: 1 } c when char.IsAsciiLetterOrDigit(c[0]) => char.ToUpperInvariant(c[0]),
            _ => Enum.TryParse<VirtualKey>(name, true, out var k) ? (int)k : -1,
        };
        // "Ctrl+Shift+R" のように「修飾キー+…+キー」で指定できる
        static int Vk(string spec)
        {
            if (spec == "") return 0;
            var parts = spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var mods = 0;
            foreach (var m in parts[..^1])
                mods |= m.ToLowerInvariant() switch { "ctrl" => ModCtrl, "shift" => ModShift, "alt" => ModAlt, "win" => ModWin, _ => 0 };
            if (parts.Length == 0) return -1;
            var b = Base(parts[^1]);
            return b < 0 ? -1 : b | mods;
        }
        var keys = (int[])_keys.Clone();
        foreach (var a in assignments)
        {
            var parts = a.Split('=', 2);
            var i = Array.FindIndex(KeyActions, x => x.Id == parts[0]);
            if (i < 0) return $"不明な操作: {parts[0]}";
            keys[i] = Vk(parts.Length > 1 ? parts[1] : "");
        }
        return ApplyKeySettings(seconds, keys);
    }

    /// <summary>"wheel=volume" "autoplay=off" "nodup=off" "film=off" "viewer=medium" "hidden=on" "pos=bottom" の形で指定。指定のないものは今のまま。</summary>
    internal string? TestApplyBehavior(IEnumerable<string> assignments)
    {
        int wheel = _videoWheel;
        bool autoPlay = _videoAutoPlay, noDup = _noDuplicateTabs, film = FileEntry.ShowFilm;
        foreach (var a in assignments)
        {
            switch (a)
            {
                case "hidden=on" or "hidden=off": ApplyShowHidden(a.EndsWith("on")); break;
                case "pos=right" or "pos=bottom": ApplyPreviewPosition(a.EndsWith("bottom")); break;
                case "viewer=large": ApplyViewerStart(0); break;
                case "viewer=medium": ApplyViewerStart(1); break;
                case "viewer=detail": ApplyViewerStart(2); break;
                case "wheel=seek": wheel = VideoWheelSeek; break;
                case "wheel=volume": wheel = VideoWheelVolume; break;
                case "wheel=zoom": wheel = VideoWheelZoom; break;
                case "autoplay=on" or "autoplay=off": autoPlay = a.EndsWith("on"); break;
                case "nodup=on" or "nodup=off": noDup = a.EndsWith("on"); break;
                case "film=on" or "film=off": film = a.EndsWith("on"); break;
                default: return $"不明な指定: {a}";
            }
        }
        ApplyBehavior(wheel, autoPlay, noDup, film);
        return null;
    }

    internal async Task<object> TestSettingsDialogAsync(string mode)
    {
        if (mode.StartsWith("key:") && _settingsDialog is not null) // key:項目番号:VirtualKey の値（0＝解除）
        {
            var p = mode.Split(':');
            _testSetKey?.Invoke(int.Parse(p[1]), int.Parse(p[2]));
            await Task.Delay(100);
            return TestSettingsState();
        }
        if (mode.StartsWith("page:") && _testNav is not null) { _testNav.SelectedIndex = int.Parse(mode[5..]); await Task.Delay(200); return TestSettingsState(); }
        if (mode == "show") { _ = ShowSettingsAsync(); await Task.Delay(300); return TestSettingsState(); }
        _settingsDialog?.Close();
        await Task.Delay(300);
        return TestSettingsState();
    }
}
