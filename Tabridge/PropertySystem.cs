using System.Runtime.InteropServices;

namespace Tabridge;

/// <summary>1つのプロパティの値。Text は表示する文字列、Number は数・日時なら並べ替えに使う値。</summary>
public readonly record struct PropValue(string Text, double? Number);

/// <summary>
/// 列の「その他…」用。Windows のプロパティシステムにある項目の一覧と、ファイルごとの値を読む
/// （エクスプローラーと同じ表示の文字列にする）。
/// </summary>
internal static class PropertySystem
{
    /// <summary>項目の一覧に出さないもの（名前と、もともとある列と同じ内容のもの）。</summary>
    private static readonly HashSet<string> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
    {
        "System.ItemNameDisplay", "System.DateModified", "System.ItemTypeText", "System.Size", "System.DateCreated", "System.DateAccessed",
        "System.Image.Dimensions", "System.Media.Duration", "System.Video.Compression", "System.Video.TotalBitrate",
        "System.Video.FrameRate", "System.Audio.Format",
    };

    private static List<(string Name, string Title)>? _all;

    /// <summary>列にできる項目（正式名と表示名。表示名の順）。初回は少し時間がかかるので UI スレッド以外から呼ぶ。</summary>
    public static IReadOnlyList<(string Name, string Title)> All()
    {
        if (_all is { } cached) return cached;
        var found = new List<(string Name, string Title)>();
        var iid = typeof(IPropertyDescriptionList).GUID;
        if (PSEnumeratePropertyDescriptions(PdefColumn, ref iid, out var obj) == 0 && obj is IPropertyDescriptionList list)
        {
            list.GetCount(out var count);
            var itemIid = typeof(IPropertyDescription).GUID;
            for (uint i = 0; i < count; i++)
            {
                if (list.GetAt(i, ref itemIid, out var item) != 0 || item is not IPropertyDescription d) continue;
                var name = Text(d.GetCanonicalName);
                var title = Text(d.GetDisplayName);
                if (name is not null && title is not null && !BuiltIn.Contains(name)) found.Add((name, title));
                Marshal.ReleaseComObject(d);
            }
            Marshal.ReleaseComObject(list);
        }
        found.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.CurrentCulture));
        return _all = found;
    }

    /// <summary>項目の表示名。この PC に無い項目なら null。</summary>
    public static string? Title(string name)
    {
        var iid = typeof(IPropertyDescription).GUID;
        if (PSGetPropertyDescriptionByName(name, ref iid, out var obj) != 0 || obj is not IPropertyDescription d) return null;
        var title = Text(d.GetDisplayName);
        Marshal.ReleaseComObject(d);
        return title;
    }

    /// <summary>ファイル（フォルダー）の項目を読む。読めない・値が無いものは空。ファイルを開くので UI スレッド以外から呼ぶ。</summary>
    public static PropValue[] Read(string path, IReadOnlyList<string> names)
    {
        var values = new PropValue[names.Count];
        Array.Fill(values, new PropValue("", null));
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref iid, out var store) != 0 || store is null) return values;
            try
            {
                for (var i = 0; i < names.Count; i++)
                {
                    if (PSGetPropertyKeyFromName(names[i], out var key) != 0 || store.GetValue(ref key, out var pv) != 0) continue;
                    try { values[i] = Convert(ref key, ref pv); }
                    finally { PropVariantClear(ref pv); }
                }
            }
            finally { Marshal.ReleaseComObject(store); }
        }
        catch { /* 読めないファイルは空欄 */ }
        return values;
    }

    private static PropValue Convert(ref PropertyKey key, ref PropVariant pv)
    {
        if (pv.vt is 0 or 1) return new PropValue("", null); // VT_EMPTY / VT_NULL
        if (PSFormatForDisplayAlloc(ref key, ref pv, 0, out var p) != 0) return new PropValue("", null);
        var text = Marshal.PtrToStringUni(p) ?? "";
        Marshal.FreeCoTaskMem(p);
        // 日時には、表示の向きを指定する見えない文字が混ざる
        text = string.Concat(text.Where(c => c is not ('\u200E' or '\u200F' or '\u202A' or '\u202C'))).ReplaceLineEndings(" ");

        double? number = null;
        if (pv.vt == 64) number = pv.p1.ToInt64();                              // VT_FILETIME
        else if (pv.vt is >= 2 and <= 7 or 11 or >= 16 and <= 23 && pv.vt != 8 && PropVariantToDouble(ref pv, out var d) == 0) number = d;
        return new PropValue(text, number);
    }

    private delegate int StringGetter(out IntPtr p);

    private static string? Text(StringGetter get)
    {
        if (get(out var p) != 0 || p == IntPtr.Zero) return null;
        var s = Marshal.PtrToStringUni(p);
        Marshal.FreeCoTaskMem(p);
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    private const int PdefColumn = 6; // PROPDESC_ENUMFILTER: 列にできる項目

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort vt, r1, r2, r3;
        public IntPtr p1, p2;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("1F9FC1D0-C39B-4B26-817F-011967D3440E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyDescriptionList
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? item);
    }

    // vtable の順。使うのはここまで
    [ComImport, Guid("6F79D558-3E96-4549-A1D1-7D75D2288814"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyDescription
    {
        [PreserveSig] int GetPropertyKey(out PropertyKey key);
        [PreserveSig] int GetCanonicalName(out IntPtr name);
        [PreserveSig] int GetPropertyType(out ushort vt);
        [PreserveSig] int GetDisplayName(out IntPtr name);
    }

    [DllImport("propsys.dll")]
    private static extern int PSEnumeratePropertyDescriptions(int filter, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? list);

    [DllImport("propsys.dll", CharSet = CharSet.Unicode)]
    private static extern int PSGetPropertyDescriptionByName(string name, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? description);

    [DllImport("propsys.dll", CharSet = CharSet.Unicode)]
    private static extern int PSGetPropertyKeyFromName(string name, out PropertyKey key);

    [DllImport("propsys.dll")]
    private static extern int PSFormatForDisplayAlloc(ref PropertyKey key, ref PropVariant value, int flags, out IntPtr text);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bindContext, int flags, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store);

    [DllImport("propsys.dll")] private static extern int PropVariantToDouble(ref PropVariant pv, out double value);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant pv);
}
