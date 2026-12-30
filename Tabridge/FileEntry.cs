using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Tabridge;

/// <summary>ファイル一覧の1行。</summary>
public sealed class FileEntry : INotifyPropertyChanged
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public bool IsDirectory { get; init; }

    /// <summary>検索結果の、見つかった場所（検索したフォルダーからの相対パス）。通常の一覧では空。</summary>
    public string Location { get; init; } = "";
    public Visibility LocationVisibility => Location.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public DateTime Modified { get; init; }
    public DateTime Created { get; init; }
    public DateTime Accessed { get; init; }
    public long Size { get; init; }

    private ImageSource? _icon;

    /// <summary>シェルのアイコン。取得できるまでは null（その間は <see cref="Glyph"/> を表示）。</summary>
    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GlyphVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TileImage)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TileGlyphVisibility)));
        }
    }

    private ImageSource? _thumb;

    /// <summary>ビューアモード用の大きい画像（画像・動画は中身のサムネイル）。ビューアモード以外では null。</summary>
    public ImageSource? Thumb
    {
        get => _thumb;
        set
        {
            _thumb = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TileImage)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TileGlyphVisibility)));
        }
    }

    /// <summary>タイルに出す画像（サムネイルがまだなら小さいアイコン）。</summary>
    public ImageSource? TileImage => _thumb ?? _icon;
    public Visibility TileGlyphVisibility => TileImage is null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>設定の「フィルムの柄」。</summary>
    internal static bool ShowFilm { get; set; } = true;

    /// <summary>アイコン表示で、動画だと分かるようにフィルムの柄を出すか。</summary>
    public Visibility FilmVisibility => ShowFilm && !IsDirectory && IconService.IsVideo(Name) ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>フィルムの柄の穴の帯に画像が重ならないための余白。</summary>
    public Thickness FilmImageMargin => FilmVisibility == Visibility.Visible ? new Thickness(0, 16, 0, 16) : default;

    public Visibility GlyphVisibility => _icon is null ? Visibility.Visible : Visibility.Collapsed;

    private bool _isCut;

    /// <summary>「切り取り」中か（エクスプローラーと同じく、アイコンを薄くする）。</summary>
    public bool IsCut
    {
        get => _isCut;
        set
        {
            if (_isCut == value) return;
            _isCut = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IconOpacity)));
        }
    }

    /// <summary>隠し属性が付いている（表示するときは、アイコンを薄くする）。</summary>
    public bool IsHidden { get; init; }

    public double IconOpacity => _isCut || IsHidden ? 0.45 : 1;

    private bool _isEditing;

    /// <summary>名前をその場で編集中か（編集中は名前の TextBlock の代わりに TextBox を出す）。</summary>
    public bool IsEditing
    {
        get => _isEditing;
        set
        {
            if (_isEditing == value) return;
            _isEditing = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NameVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EditVisibility)));
        }
    }

    public Visibility NameVisibility => _isEditing ? Visibility.Collapsed : Visibility.Visible;
    public Visibility EditVisibility => _isEditing ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Glyph => IsDirectory ? "" : ""; // Segoe Fluent Icons: Folder / Page
    /// <summary>中身を読めないもの（接続されていないドライブのブックマーク）は、日時もサイズも空欄。</summary>
    private bool Unknown => Modified == default;
    public string ModifiedText => Unknown ? "" : Modified.ToString("yyyy/MM/dd HH:mm", CultureInfo.CurrentCulture);

    public string TypeText
    {
        get
        {
            if (IsDirectory) return "ファイル フォルダー";
            return IconService.TypeName(Path.GetExtension(Name));
        }
    }

    private long? _folderSize;

    /// <summary>画像・動画・音声のプロパティ。読むまでは null（<see cref="MediaLoaded"/> で区別）。</summary>
    public MediaProps? Media { get; private set; }
    public bool MediaLoaded { get; private set; }
    /// <summary>読み込みを頼んだ（二重に頼まない）。</summary>
    public bool MediaRequested { get; set; }

    /// <summary>プロパティを読む（遅い。UI スレッド以外から呼ぶ）。対象外のファイル・フォルダーは空。</summary>
    public void LoadMedia()
    {
        if (MediaLoaded) return;
        Media = IsDirectory || !MediaInfoReader.IsCandidate(FullPath) ? MediaProps.Empty : MediaInfoReader.Read(FullPath, Modified, Size);
        MediaLoaded = true;
    }

    /// <summary>メディアのプロパティが読めたので、その列の表示を更新する（UI スレッド）。</summary>
    public void NotifyCells() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Cells"));

    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, PropValue> _props = new();   // 「その他」の列の値
    private readonly HashSet<int> _propsRequested = new();

    /// <summary>読み込みを頼んでいない「その他」の列を返し、頼んだことにする（UI スレッド）。</summary>
    public int[] TakeUnreadProps(IEnumerable<int> ids) => ids.Where(i => !_props.ContainsKey(i) && _propsRequested.Add(i)).ToArray();

    /// <summary>「その他」の列の値を読む（遅い。UI スレッド以外から呼ぶ）。</summary>
    public void LoadProps(params int[] ids)
    {
        var need = ids.Where(i => !_props.ContainsKey(i)).ToArray();
        if (need.Length == 0) return;
        var values = PropertySystem.Read(FullPath, need.Select(i => ColumnDefs.Get(i).Property!).ToArray());
        for (var i = 0; i < need.Length; i++) _props[need[i]] = values[i];
    }

    public PropValue? Prop(SortColumn id) => _props.TryGetValue((int)id, out var v) ? v : null;

    /// <summary>長さ。エクスプローラーと同じ「00:00:30」（桁がそろう。100時間以上も崩れない）。</summary>
    internal static string DurationText(TimeSpan t) => $"{(long)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";

    private static string Date(DateTime d) => d == default ? "" : d.ToString("yyyy/MM/dd HH:mm", CultureInfo.CurrentCulture);

    /// <summary>列 id の表示文字列。メディアの列は、読み込み前や値が無いときは空。</summary>
    public string CellText(SortColumn id)
    {
        var m = Media;
        return id switch
        {
            SortColumn.Modified => ModifiedText,
            SortColumn.Type => TypeText,
            SortColumn.Size => SizeText,
            SortColumn.SizeBytes => IsDirectory ? (_folderSize is { } fb ? FormatSizeBytes(fb) : "") : Unknown ? "" : FormatSizeBytes(Size),
            SortColumn.Created => Date(Created),
            SortColumn.Accessed => Date(Accessed),
            SortColumn.Dimensions => m is { Width: { } w, Height: { } h } ? $"{w} x {h}" : "",
            SortColumn.Duration => m?.DurationTicks is { } t ? DurationText(TimeSpan.FromTicks(t)) : "",
            SortColumn.VideoFormat => m?.VideoFormat ?? "",
            SortColumn.Bitrate => m?.Bitrate is { } b ? $"{b / 1000:#,0} kbps" : "",
            SortColumn.FrameRate => m?.FrameRate is { } f ? $"{f:0.##} フレーム/秒" : "",
            SortColumn.AudioFormat => m?.AudioFormat ?? "",
            _ => Prop(id)?.Text ?? "",
        };
    }

    /// <summary>フォルダーの合計サイズ（右クリックの「サイズを計算」の結果。計算するまでは null＝空欄）。一覧を読み直すと消える。</summary>
    public long? FolderSize
    {
        get => _folderSize;
        set
        {
            _folderSize = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MetaText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TileMetaText)));
        }
    }

    /// <summary>ビューアの「アイコン: 中」で名前の下に薄く並べる、更新日時・種類・サイズ。</summary>
    public string MetaText => string.Join("　", new[] { ModifiedText, TypeText, SizeText }.Where(s => !string.IsNullOrEmpty(s)).Select(NoBreak)); // 項目の途中では折り返さない

    /// <summary>タイル（アイコン表示）で名前の下に薄く出す、更新日時・サイズ。</summary>
    public string TileMetaText => string.Join("　", new[] { ModifiedText, SizeText }.Where(s => !string.IsNullOrEmpty(s)).Select(NoBreak));

    /// <summary>文字の間に WORD JOINER（U+2060）を入れて、途中で折り返されないようにする（日本語は文字ごとに折り返せてしまうため）。</summary>
    private static string NoBreak(string s) => string.Join("\u2060", s.Replace(' ', '\u00A0').Select(c => c.ToString()));

    public string SizeText => IsDirectory ? (_folderSize is { } f ? FormatSize(f) : "") : Unknown ? "" : FormatSize(Size);

    /// <summary>「サイズ（バイト単位）」列の表記。単位は付けず、3桁区切りの数だけ（例「1,234,567」）。</summary>
    public static string FormatSizeBytes(long bytes) => bytes.ToString("#,0", CultureInfo.CurrentCulture);

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} バイト";
        double v = bytes / 1024.0;
        string[] units = ["KB", "MB", "GB", "TB"];
        var i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return $"{v:#,0.#} {units[i]}";
    }
}
