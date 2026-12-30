using System.Runtime.InteropServices;

namespace Tabridge;

// 「切り取り」中のファイル・フォルダーを、エクスプローラーのようにアイコンを薄くする。
// クリップボードの変化を監視して、移動（切り取り）で置かれているパスを覚える（エクスプローラーで切り取ったものも薄くなる）。
// 貼り付け・別のコピーなどでクリップボードが変われば元に戻る。
public sealed partial class MainWindow
{
    private const uint WM_CLIPBOARDUPDATE = 0x031D;

    private delegate IntPtr ClipboardProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);
    [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, ClipboardProc proc, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, ClipboardProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    private ClipboardProc? _clipboardProc; // ネイティブ側が呼ぶので、生かしておく
    private HashSet<string> _cutPaths = new(StringComparer.OrdinalIgnoreCase);

    private void InitCutWatch()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _clipboardProc = (h, msg, w, l, _, _) =>
        {
            // 通知の中では読まず、後で読む（書いた側がまだ開いていることがある）
            if (msg == WM_CLIPBOARDUPDATE) DispatcherQueue.TryEnqueue(UpdateCutState);
            return DefSubclassProc(h, msg, w, l);
        };
        SetWindowSubclass(hwnd, _clipboardProc, (UIntPtr)2, UIntPtr.Zero);
        AddClipboardFormatListener(hwnd);
        Closed += (_, _) =>
        {
            RemoveClipboardFormatListener(hwnd);
            RemoveWindowSubclass(hwnd, _clipboardProc, (UIntPtr)2);
        };
        UpdateCutState(); // 起動前に切り取られたものも
    }

    private void UpdateCutState()
    {
        if (_windowClosed) return;
        var read = ClipboardFiles.Read(WinRT.Interop.WindowNative.GetWindowHandle(this));
        _cutPaths = new HashSet<string>(read is { Move: true } cut ? cut.Paths : [], StringComparer.OrdinalIgnoreCase);
        if (FileList.ItemsSource is IEnumerable<FileEntry> entries) ApplyCutState(entries);
    }

    private void ApplyCutState(IEnumerable<FileEntry> entries)
    {
        foreach (var e in entries) e.IsCut = _cutPaths.Contains(e.FullPath);
    }
}
