using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace Tabridge;

/// <summary>シェルのアイコン（画像・動画も中身のサムネイルは出さず、種類のアイコン）を取得してキャッシュする。UIスレッドから呼ぶこと。</summary>
public static class IconService
{
    private const uint IconSize = 16;

    // ファイルごとにアイコンが違う拡張子。キャッシュせず個別に取得する。
    private static readonly HashSet<string> PerFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".lnk", ".ico", ".cur", ".msi", ".url", ".scr", ".appref-ms",
    };

    // 画像・動画は中身のサムネイルではなく、拡張子ごとの種類アイコンにする（ユーザー指示）。
    // WinRT にはアイコンだけを取る方法がないので、SHGetFileInfo（拡張子だけで種類アイコンを返す）を使う。
    private static readonly HashSet<string> TypeIconExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".jfif", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".avif", // 画像
        ".mp4", ".m4v", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".mpg", ".mpeg", ".ts", ".3gp", ".flv", ".m2ts", ".mts",
    };

    private static readonly HashSet<string> VideoFileExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".m4v", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".mpg", ".mpeg", ".ts", ".3gp", ".flv", ".m2ts", ".mts" };

    /// <summary>動画ファイルの名前か（アイコン表示でフィルムの柄を付ける）。</summary>
    public static bool IsVideo(string name) => VideoFileExtensions.Contains(Path.GetExtension(name));

    // 同じ種類は1回だけ取得して使い回す（取得中のものも共有する）
    private static readonly Dictionary<string, Task<ImageSource?>> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly SemaphoreSlim Gate = new(1);

    public static Task<ImageSource?> GetAsync(FileEntry entry)
    {
        if (entry.IsDirectory) return Cached("<dir>", () => LoadAsync(entry.FullPath, true));

        var ext = Path.GetExtension(entry.Name);
        if (TypeIconExtensions.Contains(ext))
            return Cached(ext, () => LoadTypeIconAsync(ext));
        return ext.Length == 0 || PerFileExtensions.Contains(ext)
            ? LoadAsync(entry.FullPath, false)
            : Cached(ext, () => LoadAsync(entry.FullPath, false));
    }

    /// <summary>ビューアモード用の大きい画像。画像・動画は中身のサムネイル、他は大きいアイコン。キャッシュしない（呼ぶ側が保持する）。</summary>
    public static Task<ImageSource?> GetThumbnailAsync(FileEntry entry, uint size)
        => LoadAsync(entry.FullPath, entry.IsDirectory, size, ThumbnailMode.SingleItem);

    /// <summary>フォルダのアイコン。<paramref name="special"/> なら固有アイコン（ドライブ等）としてパスごとに取得する。</summary>
    public static Task<ImageSource?> GetFolderAsync(string path, bool special)
        => path == MainWindow.BookmarksPath ? Task.FromResult<ImageSource?>(null)   // 星のグリフのまま
            : path == MainWindow.PcPath ? LoadPcIconAsync()
            : special ? LoadAsync(path, true) : Cached("<dir>", () => LoadAsync(path, true));

    private static Task<ImageSource?> Cached(string key, Func<Task<ImageSource?>> load)
    {
        if (Cache.TryGetValue(key, out var task)) return task;

        task = load();
        Cache[key] = task;
        _ = RemoveIfFailedAsync(key, task); // 失敗（null）は覚えず、次回また取得する
        return task;
    }

    private static async Task RemoveIfFailedAsync(string key, Task<ImageSource?> task)
    {
        if (await task is null) Cache.Remove(key);
    }

    // ---- 拡張子だけから種類アイコンを取る（SHGetFileInfo） ----

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public bool fIcon;
        public int xHotspot, yHotspot;
        public IntPtr hbmMask, hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attrs, ref ShFileInfo info, uint size, uint flags);

    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, byte[]? bits,
        ref BitmapInfoHeader info, uint usage);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> TypeNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>拡張子の種類名（エクスプローラーの「種類」列と同じ。例「Markdown ソース ファイル」）。拡張子ごとにキャッシュ。どのスレッドからでも呼べる。</summary>
    public static string TypeName(string ext)
    {
        if (TypeNames.TryGetValue(ext, out var cached)) return cached;
        var info = new ShFileInfo();
        SHGetFileInfo("x" + ext, 0x80, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), ShgfiTypeName | ShgfiUseFileAttributes);
        var name = info.szTypeName;
        if (string.IsNullOrEmpty(name)) name = ext.Length == 0 ? "ファイル" : $"{ext.TrimStart('.').ToUpperInvariant()} ファイル";
        return TypeNames[ext] = name;
    }

    private const uint ShgfiTypeName = 0x400;
    private const uint ShgfiIcon = 0x100, ShgfiSmallIcon = 0x1, ShgfiUseFileAttributes = 0x10;

    /// <summary>拡張子の種類アイコン（実在しないファイルでよい）。UI スレッドから呼ぶこと（WriteableBitmap を作るため）。</summary>
    private static Task<ImageSource?> LoadTypeIconAsync(string ext)
    {
        var info = new ShFileInfo();
        SHGetFileInfo("x" + ext, 0x80 /* FILE_ATTRIBUTE_NORMAL */, ref info, (uint)Marshal.SizeOf<ShFileInfo>(),
            ShgfiIcon | ShgfiSmallIcon | ShgfiUseFileAttributes);
        return Task.FromResult(ToImageSource(info.hIcon));
    }

    /// <summary>HICON を画像にして、HICON を破棄する。取れなければ null。UI スレッドから呼ぶこと。</summary>
    private static ImageSource? ToImageSource(IntPtr hIcon)
    {
        if (hIcon == IntPtr.Zero) return null;
        try
        {
            if (!GetIconInfo(hIcon, out var iconInfo)) return null;
            try
            {
                var header = new BitmapInfoHeader { biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>() };
                var dc = GetDC(IntPtr.Zero);
                try
                {
                    GetDIBits(dc, iconInfo.hbmColor, 0, 0, null, ref header, 0); // 大きさを調べる
                    int w = header.biWidth, h = Math.Abs(header.biHeight);
                    if (w <= 0 || h <= 0) return null;
                    header.biHeight = -h; // 上から下の並び
                    header.biPlanes = 1;
                    header.biBitCount = 32;
                    header.biCompression = 0;
                    var pixels = new byte[w * h * 4];
                    GetDIBits(dc, iconInfo.hbmColor, 0, (uint)h, pixels, ref header, 0);

                    var bitmap = new WriteableBitmap(w, h);
                    pixels.CopyTo(bitmap.PixelBuffer);
                    bitmap.Invalidate();
                    return bitmap;
                }
                finally
                {
                    ReleaseDC(IntPtr.Zero, dc);
                }
            }
            finally
            {
                if (iconInfo.hbmColor != IntPtr.Zero) DeleteObject(iconInfo.hbmColor);
                if (iconInfo.hbmMask != IntPtr.Zero) DeleteObject(iconInfo.hbmMask);
            }
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    // ---- 「PC」ビュー用 ----

    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfo")]
    private static extern IntPtr SHGetFileInfoPidl(IntPtr pidl, uint attrs, ref ShFileInfo info, uint size, uint flags);

    [DllImport("shell32.dll")]
    private static extern int SHGetSpecialFolderLocation(IntPtr hwnd, int csidl, out IntPtr pidl);

    [DllImport("ole32.dll")] private static extern void CoTaskMemFree(IntPtr p);

    private const uint ShgfiLargeIcon = 0x0, ShgfiDisplayName = 0x200, ShgfiPidl = 0x8;
    private const int CsidlDrives = 0x11; // 「PC」（マイ コンピューター）

    /// <summary>シェルの表示名（ドライブなら「ローカル ディスク (C:)」のようにボリューム名つき）。UI スレッド以外から呼んでよい。</summary>
    public static string? DisplayName(string path)
    {
        var info = new ShFileInfo();
        return SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), ShgfiDisplayName) == IntPtr.Zero
            ? null
            : info.szDisplayName;
    }

    /// <summary>「PC」のアイコン（ツリー用の小さいもの）。UI スレッドから呼ぶこと。</summary>
    private static Task<ImageSource?> LoadPcIconAsync()
    {
        if (SHGetSpecialFolderLocation(IntPtr.Zero, CsidlDrives, out var pidl) != 0 || pidl == IntPtr.Zero)
            return Task.FromResult<ImageSource?>(null);
        try
        {
            var info = new ShFileInfo();
            SHGetFileInfoPidl(pidl, 0, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), ShgfiPidl | ShgfiIcon | ShgfiSmallIcon);
            return Task.FromResult(ToImageSource(info.hIcon));
        }
        finally
        {
            CoTaskMemFree(pidl);
        }
    }

    /// <summary>ファイルでないシェルの項目（機器など）の大きいアイコン。UI スレッドから呼ぶこと。</summary>
    public static ImageSource? GetShellItemIcon(string parsingName)
    {
        if (SHParseDisplayName(parsingName, IntPtr.Zero, out var pidl, 0, out _) != 0) return null;
        try
        {
            var info = new ShFileInfo();
            SHGetFileInfoPidl(pidl, 0, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), ShgfiPidl | ShgfiIcon | ShgfiLargeIcon);
            return ToImageSource(info.hIcon);
        }
        finally
        {
            CoTaskMemFree(pidl);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindContext, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

    private const uint TileIconSize = 48;

    /// <summary>ドライブのタイル用の大きいアイコン。ロック表示やクラウドの専用アイコンも、シェルのサムネイル経由なら本物が出る。</summary>
    public static async Task<ImageSource?> GetDriveIconAsync(string root)
    {
        var icon = await LoadAsync(root, true, TileIconSize);
        if (icon is not null) return icon;

        // 中身のない光学ドライブなどはサムネイルが取れないので、シェルの大きいアイコン（32px）で代用する
        var info = new ShFileInfo();
        SHGetFileInfo(root, 0, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), ShgfiIcon | ShgfiLargeIcon);
        return ToImageSource(info.hIcon);
    }

    private const int EPending = unchecked((int)0x8000000A); // 「データがまだ利用できない」。起動直後に出る一時的な失敗

    /// <summary>取得に失敗しても一時的なものなら間隔を空けて再試行する。</summary>
    private static async Task<ImageSource?> LoadAsync(string path, bool isDirectory, uint size = IconSize, ThumbnailMode mode = ThumbnailMode.ListView)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                return await LoadOnceAsync(path, isDirectory, size, mode);
            }
            catch (COMException ex) when (ex.HResult == EPending)
            {
                await Task.Delay(150 * (attempt + 1));
            }
            catch (Exception)
            {
                return null; // 取得できなければ既定のグリフのままにする
            }
        }
        return null;
    }

    private static async Task<ImageSource?> LoadOnceAsync(string path, bool isDirectory, uint size, ThumbnailMode mode)
    {
        await Gate.WaitAsync();
        try
        {
            IStorageItemProperties item = isDirectory
                ? await StorageFolder.GetFolderFromPathAsync(path)
                : await StorageFile.GetFileFromPathAsync(path);

            using var thumb = await item.GetThumbnailAsync(
                mode, size, ThumbnailOptions.UseCurrentScale);
            if (thumb is null || thumb.Size == 0) return null;

            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(thumb);
            return bitmap;
        }
        finally
        {
            Gate.Release();
        }
    }
}
