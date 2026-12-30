namespace Tabridge;

/// <summary>一覧の列の定義。id は <see cref="SortColumn"/> と同じ値（0=名前は動かせない）。</summary>
public sealed record ColumnDef(SortColumn Id, string Title, double DefaultWidth, bool Media, bool RightAligned = false, string? Property = null);

public static class ColumnDefs
{
    /// <summary>名前以外の列（メニューに並ぶ順の既定）。</summary>
    public static readonly ColumnDef[] All =
    [
        new(SortColumn.Modified, "更新日時", 150, false),
        new(SortColumn.Type, "種類", 180, false),
        new(SortColumn.Size, "サイズ", 100, false, RightAligned: true),
        new(SortColumn.SizeBytes, "サイズ（バイト単位）", 150, false, RightAligned: true),
        new(SortColumn.Created, "作成日時", 150, false),
        new(SortColumn.Accessed, "アクセス日時", 150, false),
        new(SortColumn.Dimensions, "大きさ", 110, true),
        new(SortColumn.Duration, "長さ", 80, true),
        new(SortColumn.VideoFormat, "ビデオ形式", 100, true),
        new(SortColumn.Bitrate, "ビットレート", 110, true),
        new(SortColumn.FrameRate, "フレームレート", 130, true),
        new(SortColumn.AudioFormat, "オーディオ形式", 120, true),
    ];

    /// <summary>「その他…」で足した列の id はここから（登録順。設定には正式名を順に保存するので、再起動しても同じ番号になる）。</summary>
    public const int FirstExtraId = 100;

    private static ColumnDef[] _extras = [];   // 読み取りは別スレッドもあるので、配列を差し替える

    /// <summary>「その他…」で足したことのある列（登録順）。</summary>
    public static IReadOnlyList<ColumnDef> Extras => _extras;

    /// <summary>もともとの列と、足した列。</summary>
    public static IEnumerable<ColumnDef> Every => All.Concat(_extras);

    /// <summary>プロパティ（正式名）の列を登録する。登録済みならそれを返す。</summary>
    public static ColumnDef Register(string property, string title)
    {
        var found = _extras.FirstOrDefault(c => string.Equals(c.Property, property, StringComparison.OrdinalIgnoreCase));
        if (found is not null) return found;
        var def = new ColumnDef((SortColumn)(FirstExtraId + _extras.Length), title, 140, false, Property: property);
        _extras = [.. _extras, def];
        return def;
    }

    public static bool IsExtra(SortColumn c) => (int)c >= FirstExtraId;

    public static readonly int[] DefaultVisible = [(int)SortColumn.Modified, (int)SortColumn.Type, (int)SortColumn.Size];

    public static ColumnDef Get(int id) => Every.First(c => (int)c.Id == id);
    public static bool IsKnown(int id) => Every.Any(c => (int)c.Id == id);
    public static bool IsMedia(SortColumn c) => c is >= SortColumn.Dimensions and <= SortColumn.AudioFormat;
}
