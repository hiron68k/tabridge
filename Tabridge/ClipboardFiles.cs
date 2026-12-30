using System.Runtime.InteropServices;
using System.Text;

namespace Tabridge;

/// <summary>
/// クリップボードのファイル（CF_HDROP）と、コピーか切り取りか（Preferred DropEffect）を直接読む。
/// 貼り付けをシェル任せにせず、アプリ側で何をコピー／移動したか把握するため（元に戻す履歴に積む）。
/// エクスプローラーや、このアプリの「コピー」「切り取り」が置いたものを読める。
/// </summary>
public static class ClipboardFiles
{
    private const uint CF_HDROP = 15;
    private const uint CF_DIB = 8; // CF_BITMAP を置いただけのアプリでも Windows が用意する
    private const int DROPEFFECT_COPY = 1;
    private const int DROPEFFECT_MOVE = 2;

    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFileW(IntPtr hDrop, uint index, StringBuilder? buffer, uint capacity);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr hMem);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr hMem);

    private static bool Open(IntPtr hwnd)
    {
        // 他のアプリが開いている間は失敗するので、少し待って数回試す
        for (var i = 0; i < 10; i++)
        {
            if (OpenClipboard(hwnd)) return true;
            Thread.Sleep(30);
        }
        return false;
    }

    /// <summary>クリップボードにファイルがあれば、そのパスと「移動（切り取り）か」。なければ null。</summary>
    public static (List<string> Paths, bool Move)? Read(IntPtr hwnd)
    {
        if (!IsClipboardFormatAvailable(CF_HDROP) || !Open(hwnd)) return null;
        try
        {
            var drop = GetClipboardData(CF_HDROP);
            if (drop == IntPtr.Zero) return null;

            var count = DragQueryFileW(drop, 0xFFFFFFFF, null, 0);
            var paths = new List<string>();
            for (uint i = 0; i < count; i++)
            {
                var length = DragQueryFileW(drop, i, null, 0);
                var sb = new StringBuilder((int)length + 1);
                DragQueryFileW(drop, i, sb, (uint)sb.Capacity);
                paths.Add(sb.ToString());
            }
            if (paths.Count == 0) return null;

            var move = false;
            var effectFormat = RegisterClipboardFormatW("Preferred DropEffect");
            var effect = GetClipboardData(effectFormat);
            if (effect != IntPtr.Zero)
            {
                var ptr = GlobalLock(effect);
                if (ptr != IntPtr.Zero)
                {
                    var value = Marshal.ReadInt32(ptr);
                    move = (value & DROPEFFECT_MOVE) != 0 && (value & DROPEFFECT_COPY) == 0;
                    GlobalUnlock(effect);
                }
            }
            return (paths, move);
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>クリップボードにファイルがあるか（中身は読まない）。</summary>
    public static bool HasFiles() => IsClipboardFormatAvailable(CF_HDROP);

    /// <summary>クリップボードにファイルはなく、画像があるか（中身は読まない）。</summary>
    public static bool HasImageOnly()
        => !IsClipboardFormatAvailable(CF_HDROP)
           && (IsClipboardFormatAvailable(CF_DIB) || IsClipboardFormatAvailable(RegisterClipboardFormatW("PNG")));

    /// <summary>クリップボードを空にする（切り取ったものを貼り付けたあと、同じものを二度貼れないように）。</summary>
    public static void Clear(IntPtr hwnd)
    {
        if (!Open(hwnd)) return;
        try { EmptyClipboard(); }
        finally { CloseClipboard(); }
    }
}
