using System.Runtime.InteropServices;
namespace Tabridge;

/// <summary>
/// Windows 標準のドラッグ（OLE）による右ドラッグ。デスクトップやエクスプローラーが「ここにコピー／移動」のメニューを出せる。
///
/// WinUI の StartDragAsync を使わない理由: ボタンを離したとき「ボタンなし」の DragOver をもう1回送ってから落とすので、
/// 落とし先が普通の左ドロップとみなし、メニューを出さずに移動してしまう。
/// 標準のドラッグは、そのまま呼んでもマウスの入力が届かず戻らない（WinUI が最初に押した入力を自分の窓に固定するため）。
/// そこで、ドラッグを始めた直後に右ボタンを「離して押し直した」ことにして（SendInput）、入力の行き先をドラッグ側へ移す。
/// 押し直しは一瞬だけ画面全体を覆うほぼ透明の窓に受けさせる（アプリの上で押し直すと、入力がまた WinUI に戻る。
/// 子ウィンドウを EnableWindow で止めても戻った）。
/// </summary>
internal static class ShellDrag
{
    private const int Ok = 0, DoDrop = 0x00040100, Cancel = 0x00040101, UseDefaultCursors = 0x00040102;

    /// <summary>
    /// ボタンが離れる（または Esc・左ボタンで取り消す）まで戻らない。始められなければ false。
    /// dropAt は、ボタンを離して落としたときの画面の座標（取り消したときは null）。
    /// </summary>
    public static bool RightDrag(IntPtr hwnd, IReadOnlyList<string> paths, out (int X, int Y)? dropAt)
    {
        dropAt = null;
        var pidls = new List<IntPtr>();
        var data = IntPtr.Zero;
        var source = IntPtr.Zero;
        var shield = IntPtr.Zero;
        var hook = IntPtr.Zero;
        try
        {
            foreach (var p in paths)
            {
                if (SHParseDisplayName(p, IntPtr.Zero, out var pidl, 0, out _) != 0) return false;
                pidls.Add(pidl);
            }
            if (pidls.Count == 0 || SHCreateShellItemArrayFromIDLists((uint)pidls.Count, pidls.ToArray(), out var array) != 0) return false;
            var bhid = new Guid("b8c0bd9f-ed24-455c-83e6-d5390c4fe8c4"); // BHID_DataObject
            var iid = new Guid("0000010e-0000-0000-c000-000000000046");  // IID_IDataObject
            if (array.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out data) != 0) return false;

            // ほぼ透明な窓（このスレッドで作る。ドラッグの中のメッセージ処理で応答する。完全に透明だと入力が素通りする）
            shield = CreateWindowExW(0x00080088 /* LAYERED | TOOLWINDOW | TOPMOST */, "STATIC", null, 0x80000100 /* POPUP | SS_NOTIFY */,
                0, 0, 0, 0, hwnd, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            SetLayeredWindowAttributes(shield, 0, 1, 2 /* ALPHA */);
            var drop = new Source(shield);
            source = Marshal.GetComInterfaceForObject<Source, IDropSource>(drop);
            // 利用者がボタンを離したことは、押し直しと重なるとボタンの状態からは分からないので、入力そのものを見る
            HookProc watch = drop.Watch;
            hook = SetWindowsHookExW(14 /* WH_MOUSE_LL */, watch, GetModuleHandleW(null), 0);
            // ドラッグの処理が入力を捕まえたあとに押し直す。UI スレッドはドラッグの中で止まるので、別のスレッドから
            // （DispatcherQueueTimer は、入力が届くまで動かなかった）
            _ = Task.Delay(100).ContinueWith(_ => drop.Repress(), TaskScheduler.Default);
            const uint copy = 1, move = 2, link = 4;
            var result = SHDoDragDrop(hwnd, data, source, copy | move | link, out _) >= 0;
            dropAt = drop.DropAt;
            GC.KeepAlive(watch);
            return result;
        }
        finally
        {
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            if (shield != IntPtr.Zero) DestroyWindow(shield);
            if (source != IntPtr.Zero) Marshal.Release(source);
            if (data != IntPtr.Zero) Marshal.Release(data);
            foreach (var pidl in pidls) CoTaskMemFree(pidl);
        }
    }

    // GetAsyncKeyState は物理ボタン。左右を入れ替えた設定では、論理の右ボタンは物理の左ボタン
    private static bool Swapped => GetSystemMetrics(23 /* SM_SWAPBUTTON */) != 0;
    private static bool RightDown => GetAsyncKeyState(Swapped ? 0x01 : 0x02) < 0;
    private static bool LeftDown => GetAsyncKeyState(Swapped ? 0x02 : 0x01) < 0;

    private const nint OwnInput = 0x46444454; // このアプリが起こした入力の目印

    private static void Send(uint flags, int dx = 0)
    {
        MouseInput[] input = [new() { Flags = flags, X = dx, Extra = OwnInput }];
        SendInput(1, input, Marshal.SizeOf<MouseInput>());
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [ComImport, Guid("00000121-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDropSource
    {
        [PreserveSig] int QueryContinueDrag(int escapePressed, uint keyState);
        [PreserveSig] int GiveFeedback(uint effect);
    }

    // 既定のドロップ元は、押し直す途中の状態を見て「左ドラッグ」と思い込むので、実際のボタンを見る自前のものを使う
    private sealed class Source : IDropSource
    {
        private volatile bool _repressed, _abort, _releasing, _userReleased;
        private readonly IntPtr _shield;

        public Source(IntPtr shield) => _shield = shield;

        public (int X, int Y)? DropAt { get; private set; }

        /// <summary>マウスの低レベルフック。利用者（このアプリ以外）が右ボタンを離したら覚える。</summary>
        public IntPtr Watch(int code, IntPtr wParam, IntPtr lParam)
        {
            // MSLLHOOKSTRUCT の dwExtraInfo（x64/ARM64 では 24 バイト目）。ボタンは物理のもの
            if (code >= 0 && wParam == (Swapped ? 0x0202 : 0x0205) && Marshal.ReadIntPtr(lParam, 24) != OwnInput)
                _userReleased = true;
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        public void Repress()
        {
            if (_userReleased || !RightDown)
            {
                // 押し直す前に離された。落とすと左ドロップ扱いで移動になるので取り消す
                _abort = true;
                ShowShield();
                Nudge();
            }
            else
            {
                // 「離す」と「押す」は間を空ける。一度に送ると、離しが処理される前に「押す」の行き先が決まり、アプリに戻ることがある
                _releasing = true;
                Send(Swapped ? 0x0004u : 0x0010u); // 離す
                Thread.Sleep(60);
                ShowShield();
                if (_userReleased) _abort = true; // 間に離された。押すとボタンが押されたままになる
                else
                {
                    _repressed = true;
                    Send(Swapped ? 0x0002u : 0x0008u); // 押す
                }
                Thread.Sleep(80);
                _releasing = false;
                if (_abort || !RightDown) Nudge();
            }
            Thread.Sleep(50);
            ShowWindow(_shield, 0);
        }

        // 押し直しがアプリに戻らないよう、画面全体を覆う窓で受ける（カーソルは動いているので、小さい窓だと外れる）
        private void ShowShield()
        {
            SetWindowPos(_shield, -1 /* TOPMOST */, GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79),
                0x0050 /* NOACTIVATE | SHOWWINDOW */);
            DwmFlush(); // 窓が画面に反映される前に入力を送ると、下のアプリに届くことがある
            Thread.Sleep(30);
        }

        // ドラッグの処理はマウスの入力が来ないと進まないので、1ピクセル揺らして判定させる
        private static void Nudge()
        {
            Send(0x0001u, 1);
            Send(0x0001u, -1);
        }

        public int QueryContinueDrag(int escapePressed, uint keyState)
        {
            if (escapePressed != 0 || _abort || LeftDown) return Cancel;
            if (RightDown || _releasing) return Ok;
            if (!_repressed) return Cancel;
            if (GetCursorPos(out var at)) DropAt = (at.X, at.Y);
            return DoDrop;
        }

        [DllImport("user32.dll")] private static extern bool GetCursorPos(out CursorPoint point);
        private struct CursorPoint { public int X, Y; }

        public int GiveFeedback(uint effect) => UseDefaultCursors;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public uint Type; // 0 = マウス
        private readonly uint _padding;
        public int X, Y;
        public uint Data, Flags, Time;
        public IntPtr Extra;
    }

    [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bc, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHCreateShellItemArrayFromIDLists(uint cidl, IntPtr[] pidls, out IShellItemArray array);

    [DllImport("shell32.dll")]
    private static extern int SHDoDragDrop(IntPtr hwnd, IntPtr dataObject, IntPtr dropSource, uint allowedEffects, out uint effect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string cls, string? name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookExW(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("ole32.dll")] private static extern void CoTaskMemFree(IntPtr p);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, MouseInput[] inputs, int size);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}
