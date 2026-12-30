namespace Tabridge;

/// <summary>フォルダタブ1つぶんの状態（現在のパスと戻る/進む履歴）。</summary>
public sealed class FolderTabState
{
    public string Path { get; set; } = "";

    /// <summary>ピン留め中。閉じられず、フォルダー移動は新しいタブで開く。</summary>
    public bool Pinned { get; set; }

    /// <summary>このタブの一覧に出す列の id（<see cref="SortColumn"/> の値。名前を除く）。既定は更新日時・種類・サイズ。既定と違えば保存する。</summary>
    public List<int> ShownColumns { get; set; } = ColumnDefs.DefaultVisible.ToList();
    /// <summary>このタブの一覧の並べ方。タブごとに覚え、保存する。</summary>
    public SortOrder Sort { get; set; }
    /// <summary>このタブがビューアモード（プレビューペイン＋アイコン表示）か。タブごとに覚え、保存する。</summary>
    public bool ViewerMode { get; set; }
    /// <summary>ビューアモードでないときの表示（0=アイコン大、1=アイコン中、2=詳細）。タブごとに覚え、保存する。</summary>
    public int NormalView { get; set; } = 2;
    /// <summary>ビューアモードのときの表示。null＝このタブではまだ選んでいない（設定画面の「ビューア」の表示に従う）。</summary>
    public int? ViewerView { get; set; }
    public Stack<string> Back { get; } = new();
    public Stack<string> Forward { get; } = new();

    /// <summary>このタブで検索中の文字（空なら検索していない）と、検索を始めたフォルダー。保存はしない。</summary>
    public string SearchText { get; set; } = "";
    public string? SearchPath { get; set; }

    /// <summary>次に一覧を表示したとき、選択状態にするファイル（検索結果の場所を開いたときなど）。表示したら空にする。</summary>
    public string? PendingSelect { get; set; }

    /// <summary>別のタブへ切り替えたときに覚えておく、一覧の選択とスクロール位置。次にこのタブを表示したときに1回だけ戻す。</summary>
    public ViewSnapshot? SavedView { get; set; }

    /// <summary>「サイズを計算」の結果（パス→サイズと、そのときのフォルダーの更新日時）。一覧を作り直すとき（タブの切り替え・見張りによる更新）に行へ戻す。
    /// 更新日時が変わっていたら古いので戻さない。メモリ上のみ。</summary>
    public Dictionary<string, (long Size, DateTime Modified)> FolderSizes { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>タブを離れるときの一覧の見た目（どのフォルダーの、どのファイルを選んでいて、どこまでスクロールしていたか）。</summary>
public sealed record ViewSnapshot(string Path, HashSet<string> Selected, double Offset);
