using System.Runtime.InteropServices;
using System.Text;

namespace Tabridge;

/// <summary>
/// エクスプローラーと同じシェルの右クリックメニュー（IContextMenu）。
/// 項目（選択中のファイル／フォルダー）用と、フォルダーの空き領域用の2種類。
/// 「送る」「新規作成」などの描画のため、表示中はウィンドウのメッセージを IContextMenu2/3 へ中継する。
/// </summary>
internal sealed class ShellMenu : IDisposable
{
    // ---- COM の定義（vtable の並びを正確に合わせる） ----

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CmInvokeCommandInfoEx
    {
        public uint cbSize, fMask;
        public IntPtr hwnd, lpVerb, lpParameters, lpDirectory;
        public int nShow;
        public uint dwHotKey;
        public IntPtr hIcon, lpTitle, lpVerbW, lpParametersW, lpDirectoryW, lpTitleW;
        public Point ptInvoke;
    }

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
        [PreserveSig] int InvokeCommand(ref CmInvokeCommandInfoEx info);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint type, IntPtr reserved, IntPtr name, uint cch);
    }

    [ComImport, Guid("000214f4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
        [PreserveSig] int InvokeCommand(ref CmInvokeCommandInfoEx info);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint type, IntPtr reserved, IntPtr name, uint cch);
        [PreserveSig] int HandleMenuMsg(uint msg, IntPtr wParam, IntPtr lParam);
    }

    [ComImport, Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
        [PreserveSig] int InvokeCommand(ref CmInvokeCommandInfoEx info);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint type, IntPtr reserved, IntPtr name, uint cch);
        [PreserveSig] int HandleMenuMsg(uint msg, IntPtr wParam, IntPtr lParam);
        [PreserveSig] int HandleMenuMsg2(uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
    }

    [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
    }

    // IShellFolder は CreateViewObject（6番目）までだけ定義する
    [ComImport, Guid("000214e6-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        [PreserveSig] int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string name,
            out uint eaten, out IntPtr pidl, ref uint attrs);
        [PreserveSig] int EnumObjects(IntPtr hwnd, uint flags, out IntPtr enumIdList);
        [PreserveSig] int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
        [PreserveSig] int CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);
    }

    private static Guid IidContextMenu = new("000214e4-0000-0000-c000-000000000046");
    private static Guid IidShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    private static Guid IidShellFolder = new("000214e6-0000-0000-c000-000000000046");
    private static Guid BhidSfUiObject = new("3981e225-f559-11d3-8e3a-00c04f6837d5");
    private static Guid BhidSfObject = new("3981e224-f559-11d3-8e3a-00c04f6837d5");

    // ---- P/Invoke ----

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bc, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHCreateShellItemArrayFromIDLists(uint cidl, IntPtr[] pidls, out IShellItemArray array);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid riid, out IShellItem item);

    [DllImport("ole32.dll")] private static extern void CoTaskMemFree(IntPtr p);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern int GetMenuItemCount(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMenuStringW(IntPtr menu, uint item, StringBuilder text, int max, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool InsertMenuW(IntPtr menu, uint position, uint flags, UIntPtr id, string text);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const uint CmfNormal = 0, CmfCanRename = 0x10, CmfExtendedVerbs = 0x100;
    private const uint IdFirst = 1, IdLast = 0x7FFF;
    private const uint GcsVerbW = 4;
    private const uint MfByPosition = 0x400, MfString = 0;
    private const uint TpmReturnCmd = 0x100, TpmRightButton = 0x2;
    private const uint CmicMaskUnicode = 0x4000, CmicMaskPtInvoke = 0x20000000;
    private const uint WmInitMenuPopup = 0x117, WmDrawItem = 0x2B, WmMeasureItem = 0x2C, WmMenuChar = 0x120;

    // ---- 本体 ----

    private readonly IContextMenu _menu;
    private readonly IContextMenu2? _menu2;
    private readonly IContextMenu3? _menu3;
    private readonly IntPtr _hmenu;

    private ShellMenu(IContextMenu menu, bool extended)
    {
        _menu = menu;
        _menu2 = menu as IContextMenu2;
        _menu3 = menu as IContextMenu3;
        _hmenu = CreatePopupMenu();
        var flags = CmfNormal | CmfCanRename | (extended ? CmfExtendedVerbs : 0);
        menu.QueryContextMenu(_hmenu, 0, IdFirst, IdLast, flags);
    }

    /// <summary>選択中の項目（同じフォルダー内）のメニュー。</summary>
    public static ShellMenu? ForItems(IReadOnlyList<string> paths, bool extended)
    {
        if (paths.Count == 0) return null;
        var pidls = new List<IntPtr>();
        try
        {
            foreach (var p in paths)
            {
                if (SHParseDisplayName(p, IntPtr.Zero, out var pidl, 0, out _) != 0) return null;
                pidls.Add(pidl);
            }
            if (SHCreateShellItemArrayFromIDLists((uint)pidls.Count, pidls.ToArray(), out var array) != 0) return null;
            return Bind(array, ref BhidSfUiObject, extended);
        }
        finally
        {
            foreach (var pidl in pidls) CoTaskMemFree(pidl);
        }
    }

    /// <summary>フォルダーの空き領域のメニュー（新規作成・貼り付け・表示など）。</summary>
    public static ShellMenu? ForBackground(string folder, IntPtr hwnd, bool extended)
    {
        if (SHCreateItemFromParsingName(folder, IntPtr.Zero, ref IidShellItem, out var item) != 0) return null;
        if (item.BindToHandler(IntPtr.Zero, ref BhidSfObject, ref IidShellFolder, out var pf) != 0) return null;
        try
        {
            var shellFolder = (IShellFolder)Marshal.GetObjectForIUnknown(pf);
            if (shellFolder.CreateViewObject(hwnd, ref IidContextMenu, out var pcm) != 0) return null;
            try { return new ShellMenu((IContextMenu)Marshal.GetObjectForIUnknown(pcm), extended); }
            finally { Marshal.Release(pcm); }
        }
        finally
        {
            Marshal.Release(pf);
        }
    }

    private static ShellMenu? Bind(IShellItemArray array, ref Guid bhid, bool extended)
    {
        if (array.BindToHandler(IntPtr.Zero, ref bhid, ref IidContextMenu, out var pcm) != 0) return null;
        try { return new ShellMenu((IContextMenu)Marshal.GetObjectForIUnknown(pcm), extended); }
        finally { Marshal.Release(pcm); }
    }

    /// <summary>
    /// このアプリ独自の項目を、シェルの項目の後ろ（「プロパティ」の手前）に足す。番号はシェルの範囲（IdLast）より大きい値を使い、
    /// Show が返したらアプリ側で処理する（シェルには渡さない）。
    /// </summary>
    public void AddItem(uint id, string text, char glyph = '\0')
    {
        var count = GetMenuItemCount(_hmenu);
        var position = (uint)Math.Max(0, count - 2); // 最後の「区切り線＋プロパティ」の手前
        InsertMenuW(_hmenu, position, MfByPosition | MfString, (UIntPtr)id, text);
        if (glyph == '\0') return;
        var bmp = CreateGlyphBitmap(glyph);
        if (bmp == IntPtr.Zero) return;
        _bitmaps.Add(bmp);
        var mii = new MenuItemInfo { cbSize = (uint)Marshal.SizeOf<MenuItemInfo>(), fMask = MiimBitmap, hbmpItem = bmp };
        SetMenuItemInfoW(_hmenu, id, false, ref mii);
    }

    // ---- 項目の先頭アイコン（Segoe Fluent Icons の文字を、透過つきのビットマップにする） ----

    [StructLayout(LayoutKind.Sequential)]
    private struct MenuItemInfo
    {
        public uint cbSize, fMask, fType, fState, wID;
        public IntPtr hSubMenu, hbmpChecked, hbmpUnchecked;
        public UIntPtr dwItemData;
        public IntPtr dwTypeData;
        public uint cch;
        public IntPtr hbmpItem;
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

    private const uint MiimBitmap = 0x80;
    private readonly List<IntPtr> _bitmaps = new();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetMenuItemInfoW(IntPtr menu, uint item, bool byPosition, ref MenuItemInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfoHeader bi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr dc, uint color);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextAlign(IntPtr dc, uint align);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern bool TextOutW(IntPtr dc, int x, int y, string text, int count);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(int height, int width, int esc, int orient, int weight, uint italic, uint underline, uint strike,
        uint charset, uint outPrec, uint clipPrec, uint quality, uint pitch, string face);

    /// <summary>白い文字を黒地に描き、明るさをそのまま透明度にした、プリマルチプライ済みの 32bit ビットマップ。</summary>
    private static IntPtr CreateGlyphBitmap(char glyph)
    {
        var size = (int)Math.Round(16 * GetDpiForSystem() / 96.0);
        var info = new BitmapInfoHeader { biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(), biWidth = size, biHeight = -size, biPlanes = 1, biBitCount = 32 };
        var screen = GetDC(IntPtr.Zero);
        var dc = CreateCompatibleDC(screen);
        var bmp = CreateDIBSection(screen, ref info, 0, out var bits, IntPtr.Zero, 0);
        ReleaseDC(IntPtr.Zero, screen);
        if (bmp == IntPtr.Zero) { DeleteDC(dc); return IntPtr.Zero; }
        var oldBmp = SelectObject(dc, bmp);
        var font = CreateFontW(-(int)Math.Round(size * 0.85), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 4 /*ANTIALIASED*/, 0, "Segoe Fluent Icons");
        var oldFont = SelectObject(dc, font);
        SetBkMode(dc, 1);
        SetTextColor(dc, 0xFFFFFF);
        SetTextAlign(dc, 6 /*TA_CENTER|TA_TOP*/);
        TextOutW(dc, size / 2, (int)Math.Round(size * 0.05), glyph.ToString(), 1);
        SelectObject(dc, oldFont); DeleteObject(font);
        SelectObject(dc, oldBmp); DeleteDC(dc);

        const byte fr = 0, fg = 0, fb = 0; // 前景色は黒（Win32 のポップアップメニューは OS の暗い設定でも明るい色で出る）
        var pixels = new int[size * size];
        Marshal.Copy(bits, pixels, 0, pixels.Length);
        for (int i = 0; i < pixels.Length; i++)
        {
            var p = pixels[i];
            var a = Math.Max(Math.Max((p >> 16) & 255, (p >> 8) & 255), p & 255);
            pixels[i] = (a << 24) | ((fr * a / 255) << 16) | ((fg * a / 255) << 8) | (fb * a / 255);
        }
        Marshal.Copy(pixels, 0, bits, pixels.Length);
        return bmp;
    }

    /// <summary>メニューの最上段の項目名（テスト・確認用。表示はしない）。</summary>
    public List<string> TopLevelLabels()
    {
        var list = new List<string>();
        var count = GetMenuItemCount(_hmenu);
        for (uint i = 0; i < count; i++)
        {
            var sb = new StringBuilder(256);
            GetMenuStringW(_hmenu, i, sb, sb.Capacity, MfByPosition);
            list.Add(sb.ToString());
        }
        return list;
    }

    /// <summary>コマンド番号に対応する動詞（"copy"、"delete"、"rename"、"open" など）。無ければ null。</summary>
    public string? VerbOf(uint id)
    {
        var buffer = Marshal.AllocHGlobal(512);
        try
        {
            if (_menu.GetCommandString((UIntPtr)(id - IdFirst), GcsVerbW, IntPtr.Zero, buffer, 256) != 0) return null;
            var verb = Marshal.PtrToStringUni(buffer);
            return string.IsNullOrEmpty(verb) ? null : verb;
        }
        catch
        {
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    // ---- 「新規作成」の判定 ----

    [DllImport("user32.dll")] private static extern IntPtr GetSubMenu(IntPtr menu, int position);
    [DllImport("user32.dll")] private static extern uint GetMenuItemID(IntPtr menu, int position);

    /// <summary>
    /// そのコマンドが「新規作成」で項目を作るものか。表示言語に左右されないよう、動詞 NewFolder を含むサブメニューを「新規作成」とみなす。
    /// サブメニューの中身は開いたときに作られるので、Show のあと（か PopulateSubmenus のあと）に呼ぶ。
    /// </summary>
    public bool IsNewItemCommand(uint id) => NewMenu() is var sub && sub != IntPtr.Zero && CommandsOf(sub).Contains(id);

    private IntPtr NewMenu()
    {
        for (var i = 0; i < GetMenuItemCount(_hmenu); i++)
        {
            var sub = GetSubMenu(_hmenu, i);
            if (sub != IntPtr.Zero && CommandsOf(sub).Any(c => string.Equals(VerbOf(c), "NewFolder", StringComparison.OrdinalIgnoreCase)))
                return sub;
        }
        return IntPtr.Zero;
    }

    private static List<uint> CommandsOf(IntPtr menu)
    {
        var list = new List<uint>();
        for (var i = 0; i < GetMenuItemCount(menu); i++)
        {
            var id = GetMenuItemID(menu, i);
            if (id is >= IdFirst and <= IdLast) list.Add(id); // 区切り線は 0、サブメニューは -1
        }
        return list;
    }

    /// <summary>テスト用: メニューを表示せずに、サブメニューの中身を作らせる。</summary>
    public void PopulateSubmenus()
    {
        for (var i = 0; i < GetMenuItemCount(_hmenu); i++)
        {
            var sub = GetSubMenu(_hmenu, i);
            if (sub == IntPtr.Zero) continue;
            if (_menu3 is not null) _menu3.HandleMenuMsg2(WmInitMenuPopup, sub, i, out _);
            else _menu2?.HandleMenuMsg(WmInitMenuPopup, sub, i);
        }
    }

    /// <summary>テスト用: 「新規作成」の中の、動詞か項目名が一致するコマンド番号（無ければ 0）。</summary>
    public uint FindNewItem(string name)
    {
        var sub = NewMenu();
        if (sub == IntPtr.Zero) return 0;
        foreach (var id in CommandsOf(sub))
        {
            var text = new StringBuilder(256);
            GetMenuStringW(sub, id, text, text.Capacity, 0 /*MF_BYCOMMAND*/);
            if (string.Equals(VerbOf(id), name, StringComparison.OrdinalIgnoreCase) || text.ToString().Contains(name, StringComparison.OrdinalIgnoreCase))
                return id;
        }
        return 0;
    }

    /// <summary>メニューを画面の位置に表示し、選ばれたコマンド番号を返す（何も選ばなければ 0）。</summary>
    public uint Show(IntPtr hwnd, int x, int y, bool activate = true)
    {
        _current = this;
        _subclass = Subclass;
        SetWindowSubclass(hwnd, _subclass, (UIntPtr)1, UIntPtr.Zero);
        try
        {
            if (activate) SetForegroundWindow(hwnd); // これがないとメニュー外のクリックで閉じない
            return TrackPopupMenuEx(_hmenu, TpmReturnCmd | TpmRightButton, x, y, hwnd, IntPtr.Zero);
        }
        finally
        {
            RemoveWindowSubclass(hwnd, _subclass, (UIntPtr)1);
            _current = null;
        }
    }

    /// <summary>コマンド番号で実行する。</summary>
    public bool Invoke(uint id, IntPtr hwnd, int x, int y)
        => InvokeRaw((IntPtr)(id - IdFirst), IntPtr.Zero, hwnd, x, y);

    /// <summary>動詞の名前で実行する（"copy"、"paste" など）。</summary>
    public bool InvokeVerb(string verb, IntPtr hwnd)
    {
        var ansi = Marshal.StringToHGlobalAnsi(verb);
        var wide = Marshal.StringToHGlobalUni(verb);
        try { return InvokeRaw(ansi, wide, hwnd, 0, 0); }
        finally { Marshal.FreeHGlobal(ansi); Marshal.FreeHGlobal(wide); }
    }

    private bool InvokeRaw(IntPtr verb, IntPtr verbW, IntPtr hwnd, int x, int y)
    {
        var info = new CmInvokeCommandInfoEx
        {
            cbSize = (uint)Marshal.SizeOf<CmInvokeCommandInfoEx>(),
            fMask = CmicMaskUnicode | CmicMaskPtInvoke,
            hwnd = hwnd,
            lpVerb = verb,
            lpVerbW = verbW != IntPtr.Zero ? verbW : verb,
            nShow = 1,
            ptInvoke = new Point { X = x, Y = y },
        };
        return _menu.InvokeCommand(ref info) == 0;
    }

    // 表示中、メニューの描画に関するメッセージをシェルの拡張へ中継する
    private static ShellMenu? _current;
    private static SubclassProc? _subclass;

    private static IntPtr Subclass(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        if (_current is { } m && msg is WmInitMenuPopup or WmDrawItem or WmMeasureItem or WmMenuChar)
        {
            if (m._menu3 is not null)
            {
                if (m._menu3.HandleMenuMsg2(msg, wParam, lParam, out var result) == 0) return result;
            }
            else if (m._menu2 is not null && m._menu2.HandleMenuMsg(msg, wParam, lParam) == 0)
            {
                return IntPtr.Zero;
            }
        }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        DestroyMenu(_hmenu);
        foreach (var b in _bitmaps) DeleteObject(b);
        Marshal.ReleaseComObject(_menu);
    }
}
