namespace Tabridge;

/// <summary>一覧の並べ替えの列。</summary>
public enum SortColumn
{
    Name = 0, Modified = 1, Type = 2, Size = 3, Created = 4, Accessed = 5,
    // 以下はプロパティシステムから読む（メディア用）。並べ替えには全件の読み込みが要る
    Dimensions = 6, Duration = 7, VideoFormat = 8, Bitrate = 9, FrameRate = 10, AudioFormat = 11,
    SizeBytes = 12,   // 「サイズ（バイト単位）」。並べ方はサイズと同じ（メディア用ではない）
}

/// <summary>一覧の並べ方（列と向き）。タブごとに持つ。既定は名前の昇順。</summary>
public readonly record struct SortOrder(SortColumn Column, bool Descending);

/// <summary>
/// 一覧の並び。フォルダーは常にファイルより先（エクスプローラーと同じ）。同じ値のときは名前の昇順（検索結果は場所の順）。
/// 種類・サイズはフォルダー同士では差が無い（サイズは未計算なら空）ので、フォルダーは名前順になる。
/// </summary>
public static class FileSorter
{
    public static void Sort(List<FileEntry> list, SortOrder order)
    {
        if (ColumnDefs.IsMedia(order.Column)) foreach (var e in list) e.LoadMedia(); // 値が要る（キャッシュ済みなら速い）
        if (ColumnDefs.IsExtra(order.Column)) foreach (var e in list) e.LoadProps((int)order.Column);
        list.Sort((a, b) => Compare(a, b, order));
    }

    public static int Compare(FileEntry a, FileEntry b, SortOrder order)
    {
        if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;

        var c = order.Column switch
        {
            SortColumn.Modified => a.Modified.CompareTo(b.Modified),
            SortColumn.Type => a.IsDirectory ? 0 : StringComparer.CurrentCultureIgnoreCase.Compare(a.TypeText, b.TypeText),
            SortColumn.Size or SortColumn.SizeBytes => a.IsDirectory ? 0 : a.Size.CompareTo(b.Size),
            SortColumn.Created => a.Created.CompareTo(b.Created),
            SortColumn.Accessed => a.Accessed.CompareTo(b.Accessed),
            SortColumn.Dimensions => Cmp((long?)a.Media?.Width * a.Media?.Height, (long?)b.Media?.Width * b.Media?.Height),
            SortColumn.Duration => Cmp(a.Media?.DurationTicks, b.Media?.DurationTicks),
            SortColumn.Bitrate => Cmp(a.Media?.Bitrate, b.Media?.Bitrate),
            SortColumn.FrameRate => Cmp(a.Media?.FrameRate, b.Media?.FrameRate),
            SortColumn.VideoFormat => StringComparer.CurrentCultureIgnoreCase.Compare(a.Media?.VideoFormat ?? "", b.Media?.VideoFormat ?? ""),
            SortColumn.AudioFormat => StringComparer.CurrentCultureIgnoreCase.Compare(a.Media?.AudioFormat ?? "", b.Media?.AudioFormat ?? ""),
            _ when ColumnDefs.IsExtra(order.Column) => Props(a.Prop(order.Column), b.Prop(order.Column)),
            _ => Names(a, b),
        };
        if (c != 0) return order.Descending ? -c : c;

        // 同じ値のときは、並べる向きに関わらず名前の昇順
        c = Names(a, b);
        return c != 0 ? c : StringComparer.CurrentCultureIgnoreCase.Compare(a.Location, b.Location);
    }

    /// <summary>「その他」の列: 値の無いものは最小。数・日時は値で、ほかは表示の文字を自然順で比べる。</summary>
    private static int Props(PropValue? a, PropValue? b)
    {
        var (x, y) = (a?.Text ?? "", b?.Text ?? "");
        if (x.Length == 0 || y.Length == 0) return x.Length.CompareTo(0) - y.Length.CompareTo(0);
        return a!.Value.Number is { } m && b!.Value.Number is { } n ? m.CompareTo(n) : StrCmpLogicalW(x, y);
    }

    private static int Cmp<T>(T? a, T? b) where T : struct, IComparable<T>
        => a is null ? (b is null ? 0 : -1) : b is null ? 1 : a.Value.CompareTo(b.Value);

    /// <summary>名前は自然順（1, 2, 10。エクスプローラーと同じ <c>StrCmpLogicalW</c>）。</summary>
    internal static int Names(FileEntry a, FileEntry b) => StrCmpLogicalW(a.Name, b.Name);

    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string x, string y);
}
