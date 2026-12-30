using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Tabridge;

/// <summary>画像・動画・音声のプロパティ（大きさ・長さ・エンコード等）。値が無いものは null。</summary>
public sealed record MediaProps(
    int? Width, int? Height, long? DurationTicks, string? VideoFormat, long? Bitrate, double? FrameRate, string? AudioFormat)
{
    public static readonly MediaProps Empty = new(null, null, null, null, null, null, null);
}

/// <summary>
/// Windows のプロパティシステム（IPropertyStore）から、エクスプローラーの「大きさ」「長さ」等と同じ値を読む。
/// ファイルを開いて読むので遅い（UI スレッドでは呼ばない）。結果はパス・更新日時・サイズごとにキャッシュ。
/// webm／mkv のようにプロパティハンドラーが無い形式は、Matroska を自前で読んだ表示サイズだけ補う。
/// </summary>
internal static class MediaInfoReader
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mov", ".avi", ".wmv", ".mkv", ".webm", ".flv", ".mpg", ".mpeg", ".ts", ".m2ts", ".mts", ".3gp", ".ogv",
        ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".oga", ".opus", ".wma",
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".heic", ".heif", ".avif", ".jxr", ".ico",
    };

    /// <summary>プロパティを読む価値のある拡張子か（それ以外のファイルは開かない）。</summary>
    public static bool IsCandidate(string path) => Extensions.Contains(Path.GetExtension(path));

    private static readonly ConcurrentDictionary<string, MediaProps> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static MediaProps Read(string path, DateTime modified, long size)
    {
        var key = $"{path}|{modified.Ticks}|{size}";
        if (Cache.TryGetValue(key, out var hit)) return hit;
        var props = ReadUncached(path);
        if (Cache.Count > 200000) Cache.Clear();
        return Cache[key] = props;
    }

    private static MediaProps ReadUncached(string path)
    {
        int? w = null, h = null;
        long? dur = null, bitrate = null;
        string? vfmt = null, afmt = null;
        double? fps = null;
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref iid, out var store) != 0 || store is null) return Fallback(path);
            try
            {
                w = Int(store, VideoWidth) ?? Int(store, ImageWidth);
                h = Int(store, VideoHeight) ?? Int(store, ImageHeight);
                dur = Long(store, Duration);
                vfmt = FriendlyVideo(Str(store, VideoCompression) ?? Str(store, VideoFourCC));
                bitrate = Long(store, TotalBitrate) ?? Long(store, VideoBitrate) ?? Long(store, AudioBitrate);
                if (Long(store, FrameRate) is { } fr and > 0) fps = fr / 1000.0;
                afmt = FriendlyAudio(Str(store, AudioFormat) ?? Str(store, AudioCompression));
            }
            finally { Marshal.ReleaseComObject(store); }
        }
        catch { /* 読めないファイルは空欄 */ }

        if (w is null && Path.GetExtension(path).ToLowerInvariant() is ".webm" or ".mkv" && MatroskaInfo.TryRead(path) is { } mk)
        {
            w = (int)mk.DisplayW; h = (int)mk.DisplayH;
        }
        return new MediaProps(w > 0 ? w : null, h > 0 ? h : null, dur > 0 ? dur : null,
            string.IsNullOrWhiteSpace(vfmt) ? null : vfmt.Trim(), bitrate > 0 ? bitrate : null, fps, string.IsNullOrWhiteSpace(afmt) ? null : afmt.Trim());
    }

    /// <summary>「{34363248-0000-0010-8000-00AA00389B71}」のような FourCC の GUID を、読める名前（H.264 など）にする。</summary>
    private static string? FriendlyVideo(string? s)
    {
        var code = FourCc(s);
        return code switch
        {
            null => s,
            "H264" or "AVC1" or "X264" => "H.264",
            "HEVC" or "HVC1" or "HEV1" or "H265" => "H.265",
            "AV01" => "AV1",
            "VP80" => "VP8",
            "VP90" => "VP9",
            "MP4V" or "XVID" or "DIVX" or "FMP4" => "MPEG-4",
            "MPG1" => "MPEG-1",
            "MPG2" or "MP2V" => "MPEG-2",
            "WMV1" or "WMV2" or "WMV3" => "WMV",
            "WVC1" => "VC-1",
            "MJPG" => "Motion JPEG",
            _ => code,
        };
    }

    /// <summary>WAVE のフォーマットタグ（GUID の先頭）を、読める名前にする。</summary>
    private static string? FriendlyAudio(string? s)
    {
        if (s is null || !Guid.TryParse(s, out var g)) return s;
        var tag = BitConverter.ToUInt32(g.ToByteArray(), 0);
        return tag switch
        {
            0x1 => "PCM", 0x3 => "PCM (float)", 0x2 => "ADPCM", 0x55 => "MP3", 0xFF or 0x1600 or 0x1601 or 0x1602 or 0x1610 or 0xA106 => "AAC",
            0x160 or 0x161 or 0x162 or 0x163 => "WMA", 0x2000 => "AC-3", 0x2001 => "DTS", 0xF1AC => "FLAC", 0x704F or 0x7FFF => "Opus", 0x674F or 0x6750 or 0x6751 => "Vorbis",
            _ => $"0x{tag:X}",
        };
    }

    private static string? FourCc(string? s)
    {
        if (s is null || !Guid.TryParse(s, out var g)) return s is { Length: 4 } ? s.ToUpperInvariant() : null;
        var b = g.ToByteArray();
        var tag = System.Text.Encoding.ASCII.GetString(b, 0, 4);
        return tag.All(c => c is >= ' ' and < (char)127) ? tag.ToUpperInvariant() : null;
    }

    private static MediaProps Fallback(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is ".webm" or ".mkv" && MatroskaInfo.TryRead(path) is { } mk)
            return MediaProps.Empty with { Width = (int)mk.DisplayW, Height = (int)mk.DisplayH };
        return MediaProps.Empty;
    }

    // ---- プロパティキー（propkey.h） ----

    private static readonly Guid MediaFmt = new("64440490-4C8B-11D1-8B70-080036B11A03");
    private static readonly Guid VideoFmt = new("64440491-4C8B-11D1-8B70-080036B11A03");
    private static readonly Guid ImageFmt = new("6444048F-4C8B-11D1-8B70-080036B11A03");

    private static readonly PropertyKey Duration = new(MediaFmt, 3);
    private static readonly PropertyKey AudioFormat = new(MediaFmt, 2);
    private static readonly PropertyKey AudioBitrate = new(MediaFmt, 4);
    private static readonly PropertyKey AudioCompression = new(MediaFmt, 10);
    private static readonly PropertyKey VideoFourCC = new(VideoFmt, 44);
    private static readonly PropertyKey VideoWidth = new(VideoFmt, 3);
    private static readonly PropertyKey VideoHeight = new(VideoFmt, 4);
    private static readonly PropertyKey FrameRate = new(VideoFmt, 6);
    private static readonly PropertyKey VideoBitrate = new(VideoFmt, 8);
    private static readonly PropertyKey VideoCompression = new(VideoFmt, 10);
    private static readonly PropertyKey TotalBitrate = new(VideoFmt, 43);
    private static readonly PropertyKey ImageWidth = new(ImageFmt, 3);
    private static readonly PropertyKey ImageHeight = new(ImageFmt, 4);

    private static int? Int(IPropertyStore s, PropertyKey k) => Long(s, k) is { } v and > 0 and < int.MaxValue ? (int)v : null;

    private static long? Long(IPropertyStore s, PropertyKey k)
    {
        if (s.GetValue(ref k, out var pv) != 0) return null;
        try
        {
            if (pv.vt == 0 || pv.vt == 1) return null; // VT_EMPTY / VT_NULL
            return PropVariantToUInt64WithDefault(ref pv, ulong.MaxValue) is var v && v != ulong.MaxValue ? (long)v : null;
        }
        finally { PropVariantClear(ref pv); }
    }

    private static string? Str(IPropertyStore s, PropertyKey k)
    {
        if (s.GetValue(ref k, out var pv) != 0) return null;
        try
        {
            if (pv.vt == 0 || pv.vt == 1) return null;
            return PropVariantToStringAlloc(ref pv, out var p) == 0 ? ReadAndFree(p) : null;
        }
        finally { PropVariantClear(ref pv); }
    }

    private static string? ReadAndFree(IntPtr p)
    {
        var s = Marshal.PtrToStringUni(p);
        Marshal.FreeCoTaskMem(p);
        return s;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid fmtid;
        public uint pid;
        public PropertyKey(Guid f, uint p) { fmtid = f; pid = p; }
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
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bindContext, int flags, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store);

    [DllImport("propsys.dll")] private static extern ulong PropVariantToUInt64WithDefault(ref PropVariant pv, ulong def);
    [DllImport("propsys.dll")] private static extern int PropVariantToStringAlloc(ref PropVariant pv, out IntPtr str);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant pv);
}
