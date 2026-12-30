using System.Text.Json;

namespace Tabridge;

/// <summary>保存する設定。今後、タブや列幅などもここへ足していく。</summary>
public sealed class AppSettings
{
    public WindowSettings Window { get; set; } = new();

    /// <summary>作業グループ（下部タブの並び順どおり）。</summary>
    public List<GroupSettings> Groups { get; set; } = new();

    /// <summary>最後に選択していた作業グループの位置。</summary>
    public int ActiveGroup { get; set; }

    /// <summary>文字の大きさ。0=小、1=中（既定）、2=大。</summary>
    public int FontLevel { get; set; } = 1;
    public bool VideoRepeat { get; set; }

    // ---- 好みが分かれる動き（設定画面で切り替える） ----
    /// <summary>動画の上のホイール。0=シーク（既定）、1=音量、2=拡大縮小。Ctrl+ホイールはいつも拡大縮小。</summary>
    public int VideoWheel { get; set; }
    /// <summary>動画を選んだら自動で再生する。</summary>
    public bool VideoAutoPlay { get; set; } = true;
    /// <summary>同じグループに重複タブを作らない（中クリックとピン留めタブからの移動。開いていれば、そのタブへ切り替える）。</summary>
    public bool NoDuplicateTabs { get; set; } = true;
    /// <summary>アイコン表示の動画にフィルムの柄を出す。</summary>
    public bool VideoFilm { get; set; } = true;

    /// <summary>動画のシーク秒数（1〜99）と操作キー（VirtualKey の値）。設定画面で変える。</summary>
    public int SeekSeconds { get; set; } = 10;       // 小
    public string GroupStartFolder { get; set; } = "";  // 新しい作業グループの最初のフォルダー（空＝ホーム）
    public int SeekSecondsMid { get; set; } = 30;    // 中
    public int SeekSecondsLarge { get; set; } = 60;  // 大
    /// <summary>操作キー（操作の id → VirtualKey の値。0＝未設定）。id は MainWindow.Settings.cs の KeyActions。無い id は既定のキー。</summary>
    public Dictionary<string, int> Keys { get; set; } = new();

    /// <summary>以前の、アプリ全体で1つだった「ビューアモードでないときの表示」。今はタブごと（<see cref="GroupSettings.TabNormalViews"/>）で、古い設定を引き継ぐときだけ読む。</summary>
    public int NormalView { get; set; } = 2;

    /// <summary>ビューアモードで、表示を選んでいないタブの表示。0=アイコン大（既定）、1=アイコン中、2=詳細。</summary>
    public int ViewerStartView { get; set; }

    /// <summary>隠し属性のファイル・フォルダーを表示する。</summary>
    public bool ShowHidden { get; set; }

    /// <summary>詳細表示の列の並び（更新日時=1、種類=2、サイズ=3 の並べ替え。名前は常に先頭）。</summary>
    public List<int> ColumnOrder { get; set; } = [1, 2, 3];

    /// <summary>プレビューペインの幅。</summary>
    public double PreviewWidth { get; set; } = 360;
    /// <summary>ファイル一覧の右端からプレビューペインの左端までの間隔（px）。既定は20。境界線をドラッグすると変わる。
    /// ペインの幅は、この間隔を保つようにウィンドウの大きさに合わせて決まる。</summary>
    public double PreviewGap { get; set; } = 20;

    /// <summary>プレビューペインをファイル一覧の下に置く（false＝右）。</summary>
    public bool PreviewBottom { get; set; }
    /// <summary>下に置くときの高さ（本体の高さに対する割合）。</summary>
    public double PreviewBottomRatio { get; set; } = 0.5;

    /// <summary>以前の、アプリ全体で1つだった並べ方。今はタブごと（<see cref="GroupSettings.TabSorts"/>）で、古い設定を引き継ぐときだけ読む。</summary>
    public int SortColumn { get; set; }
    public bool SortDescending { get; set; }

    /// <summary>列の「その他…」で足したプロパティの正式名（足した順。順番が列の番号になる）。</summary>
    public List<string> ExtraColumns { get; set; } = new();

    // ---- 読み書き ----

    /// <summary>設定ファイルの場所を差し替える（テストモード用。普通は null）。</summary>
    public static string? PathOverride { get; set; }

    /// <summary>設定ファイルと同じ場所にある別ファイルのパス（ブックマークなど）。テストモードでは設定ファイルの隣の別名。</summary>
    public static string SiblingPath(string name) => PathOverride is null
        ? Path.Combine(DataFolder, name)
        : PathOverride + "." + name;

    private static string FilePath => PathOverride ?? Path.Combine(DataFolder, "settings.json");

    /// <summary>設定を置くフォルダー（<c>%APPDATA%\Tabridge</c>）。以前の名前のフォルダーしか無ければ、中身を引き継ぐ。</summary>
    private static string DataFolder
    {
        get
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var folder = Path.Combine(appData, "Tabridge");
            CopyOldSettings(Path.Combine(appData, "FileDeck"), folder);
            return folder;
        }
    }

    /// <summary>新しいフォルダーがまだ無いときだけ、以前の名前（FileDeck）の設定とブックマークを写す。元は残す。</summary>
    internal static void CopyOldSettings(string oldFolder, string newFolder)
    {
        if (Directory.Exists(newFolder) || !Directory.Exists(oldFolder)) return;
        try
        {
            // 途中で失敗しても半端なフォルダーが残らないように、別名で作ってから名前を変える
            var work = newFolder + ".tmp";
            Directory.CreateDirectory(work);
            foreach (var name in new[] { "settings.json", "bookmarks.json" })
            {
                var source = Path.Combine(oldFolder, name);
                if (File.Exists(source)) File.Copy(source, Path.Combine(work, name), overwrite: true);
            }
            Directory.Move(work, newFolder);
        }
        catch (Exception)
        {
            // 引き継げなくても、既定の設定で起動する（次の起動でもう一度試す）
        }
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // 日本語を \uXXXX にしない
    };

    public static AppSettings Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new()
                : new();
        }
        catch (Exception)
        {
            return new(); // 壊れていたら既定値で起動する
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception)
        {
            // 保存できなくてもアプリは続行する
        }
    }
}

/// <summary>ウィンドウの位置とサイズ（物理ピクセル）。未保存なら null。</summary>
public sealed class WindowSettings
{
    public int? X { get; set; }
    public int? Y { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public bool Maximized { get; set; }
}

/// <summary>作業グループ1つぶん。フォルダタブはパスだけ保存する（履歴は保存しない）。</summary>
public sealed class GroupSettings
{
    public string Name { get; set; } = "";
    public int SelectedTab { get; set; }
    public List<string> Tabs { get; set; } = new();
    /// <summary>ピン留めしているタブの番号（Tabs の添字）。</summary>
    public List<int> PinnedTabs { get; set; } = new();
    /// <summary>ビューアモードのタブの番号（Tabs の添字）。</summary>
    public List<int> ViewerTabs { get; set; } = new();
    /// <summary>タブごとに出す列（Tabs の添字 → 列 id）。無いタブは既定（更新日時・種類・サイズ）。</summary>
    public Dictionary<int, List<int>> TabColumns { get; set; } = new();
    /// <summary>タブごとの並べ方（Tabs の添字 → 並べ方）。無いタブは名前の昇順。null は古い設定（全体の並べ方を引き継ぐ）。</summary>
    public Dictionary<int, SortOrder>? TabSorts { get; set; }
    /// <summary>タブごとのビューアモードでないときの表示（Tabs の添字 → 0/1）。無いタブは詳細。null は古い設定（全体の表示を引き継ぐ）。</summary>
    public Dictionary<int, int>? TabNormalViews { get; set; }
    /// <summary>タブごとのビューアモードの表示（Tabs の添字 → 0/1/2）。無いタブは設定画面の表示に従う。</summary>
    public Dictionary<int, int> TabViewerViews { get; set; } = new();
    /// <summary>グループの色（"#RRGGBB"。空＝色なし）。</summary>
    public string Color { get; set; } = "";
    /// <summary>グループのアイコン（Segoe Fluent Icons の1文字。空＝既定）。</summary>
    public string Icon { get; set; } = "";
}
