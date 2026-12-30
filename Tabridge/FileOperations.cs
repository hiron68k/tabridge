using System.Runtime.InteropServices;

namespace Tabridge;

/// <summary>ファイルのコピー・移動。シェル標準の進行状況・上書き確認ダイアログを使う。</summary>
public static class FileOperations
{
    private const uint FO_MOVE = 0x0001;
    private const uint FO_COPY = 0x0002;
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_ALLOWUNDO = 0x0040; // 元に戻せるようにする（削除時はごみ箱）
    private const ushort FOF_RENAMEONCOLLISION = 0x0008; // 同名があれば確認せず別名にする（「名前 - コピー」）

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCT op);

    /// <summary>
    /// <paramref name="sources"/> を <paramref name="destFolder"/> へコピー／移動する。
    /// 完了（中断されなかった）なら true。時間がかかるので UI スレッド以外から呼ぶこと。
    /// </summary>
    public static bool Transfer(IntPtr owner, IEnumerable<string> sources, string destFolder, bool move)
    {
        var list = sources.ToList();
        // 同じフォルダーの中へのコピー（コピー→同じ場所に貼り付け）は、確認ではなく別名（「名前 - コピー」）で作る
        var sameFolder = !move && list.All(s => string.Equals(
            Path.GetDirectoryName(s.TrimEnd('\\', '/'))?.TrimEnd('\\', '/'), destFolder.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase));
        var op = new SHFILEOPSTRUCT
        {
            hwnd = owner,
            wFunc = move ? FO_MOVE : FO_COPY,
            // 複数指定は NUL 区切りで、末尾は NUL 2つ
            pFrom = string.Join('\0', list) + "\0\0",
            pTo = destFolder + "\0\0",
            fFlags = (ushort)(FOF_ALLOWUNDO | (sameFolder ? FOF_RENAMEONCOLLISION : 0)),
        };
        return SHFileOperationW(ref op) == 0 && !op.fAnyOperationsAborted;
    }

    /// <summary>ごみ箱へ移す（元に戻せる削除）。完了（中断されなかった）なら true。時間がかかるので UI スレッド以外から呼ぶこと。</summary>
    public static bool Delete(IntPtr owner, IEnumerable<string> paths)
    {
        var op = new SHFILEOPSTRUCT
        {
            hwnd = owner,
            wFunc = FO_DELETE,
            pFrom = string.Join('\0', paths) + "\0\0",
            pTo = "\0\0",
            fFlags = FOF_ALLOWUNDO,
        };
        return SHFileOperationW(ref op) == 0 && !op.fAnyOperationsAborted;
    }

    /// <summary>1つの項目を、フルパスで指定した場所へ移動する（名前も変わりうる）。</summary>
    public static bool MoveTo(IntPtr owner, string from, string to)
    {
        var op = new SHFILEOPSTRUCT
        {
            hwnd = owner,
            wFunc = FO_MOVE,
            pFrom = from + "\0\0",
            pTo = to + "\0\0",
            fFlags = FOF_ALLOWUNDO,
        };
        return SHFileOperationW(ref op) == 0 && !op.fAnyOperationsAborted;
    }

    /// <summary>ドライブ（ルート）が同じか。同じなら移動、違えばコピーを既定にするために使う。</summary>
    public static bool SameRoot(string a, string b)
        => string.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// このコピー／移動が意味を持つか。すでにそのフォルダーにある、または自分自身やその中へは不可。
    /// </summary>
    public static bool IsMeaningful(string source, string destFolder, bool move = true)
    {
        var src = source.TrimEnd('\\', '/');
        var dest = destFolder.TrimEnd('\\', '/');
        var parent = Path.GetDirectoryName(src);
        // 同じフォルダーへの移動は何も起きない。コピーは「名前 - コピー」ができるので意味がある
        if (move && string.Equals(parent?.TrimEnd('\\', '/'), dest, StringComparison.OrdinalIgnoreCase)) return false;
        if (string.Equals(src, dest, StringComparison.OrdinalIgnoreCase)) return false;
        if (dest.StartsWith(src + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
}
