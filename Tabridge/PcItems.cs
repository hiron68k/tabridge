using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Tabridge;

/// <summary>
/// 「PC」ビューの、ドライブ以外の材料: 切断中のネットワークドライブ、機器（メディア サーバー・スマートフォン等）、
/// ネットワークの場所。
/// </summary>
internal static class PcItems
{
    /// <summary>シェルの「PC」にあるドライブ以外の項目。Network=「ネットワークの場所」に出すもの。</summary>
    public sealed record ShellEntry(string Name, string ParsingName, bool Network);

    /// <summary>「次回も接続する」で覚えているネットワークドライブ（ドライブ文字の大文字 → 接続先）。</summary>
    public static Dictionary<char, string> Remembered()
    {
        var found = new Dictionary<char, string>();
        try
        {
            using var network = Registry.CurrentUser.OpenSubKey("Network");
            foreach (var letter in network?.GetSubKeyNames() ?? [])
            {
                using var key = network!.OpenSubKey(letter);
                if (letter.Length == 1 && key?.GetValue("RemotePath") is string remote)
                    found[char.ToUpperInvariant(letter[0])] = remote;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return found;
    }

    /// <summary>マップ済みドライブの接続先（サーバーには問い合わせないので、切れていても速い）。分からなければ null。</summary>
    public static string? RemoteOf(char letter)
    {
        var remote = new StringBuilder(1024);
        var length = remote.Capacity;
        return WNetGetConnectionW(letter + ":", remote, ref length) == 0 ? remote.ToString() : null;
    }

    /// <summary>接続前のドライブの名前。エクスプローラーの形「share (\\server) (Z:)」。</summary>
    public static string NetworkName(char letter, string? remote)
    {
        if (remote is null || !remote.StartsWith(@"\\")) return $"ネットワーク ドライブ ({letter}:)";
        var parts = remote.TrimEnd('\\')[2..].Split('\\', 2);
        return parts.Length == 2 ? $@"{parts[1]} (\\{parts[0]}) ({letter}:)" : $"{remote} ({letter}:)";
    }

    /// <summary>覚えている接続をつなぎ直す（資格情報が要るときは Windows の入力画面が出る）。つながれば true。</summary>
    public static bool Restore(nint owner, char letter) => WNetRestoreSingleConnectionW(owner, letter + ":", true) == 0;

    /// <summary>シェルの「PC」を列挙して、ドライブ以外を返す。機器の応答を待つことがあるので、UI の外（専用の STA スレッド）で読む。</summary>
    public static Task<List<ShellEntry>> ReadShellEntriesAsync()
    {
        var done = new TaskCompletionSource<List<ShellEntry>>();
        var thread = new Thread(() =>
        {
            var list = new List<ShellEntry>();
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
                foreach (dynamic item in shell.NameSpace(17 /* PC */).Items())
                {
                    string path = item.Path, name = item.Name;
                    if (path.Length <= 3 && path.Length >= 2 && path[1] == ':') continue; // ドライブは別に読む
                    // ファイルとして扱えるもの＝「ネットワークの場所の追加」で作ったもの。uuid: はネットワーク上の機器
                    var network = (bool)item.IsFileSystem || path.Contains(@"\uuid:", StringComparison.OrdinalIgnoreCase);
                    list.Add(new ShellEntry(name, path, network));
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                // 列挙できなければ、ドライブだけを出す
            }
            done.SetResult(list);
        }) { IsBackground = true, Name = "PcItems" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    /// <summary>エクスプローラーでダブルクリックしたのと同じ（既定の操作）で開く。</summary>
    public static bool Open(nint owner, string parsingName)
    {
        if (SHParseDisplayName(parsingName, 0, out var pidl, 0, out _) != 0) return false;
        try
        {
            var info = new ShellExecuteInfo { Size = Marshal.SizeOf<ShellExecuteInfo>(), Mask = 0x0000000C /* SEE_MASK_INVOKEIDLIST */, Owner = owner, IdList = pidl, Show = 1 };
            return ShellExecuteExW(ref info);
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ShellExecuteInfo
    {
        public int Size; public uint Mask; public nint Owner;
        public nint Verb, File, Parameters, Directory;
        public int Show; public nint Instance, IdList, Class, KeyClass;
        public uint HotKey; public nint Icon, Process;
    }

    [DllImport("shell32.dll")] private static extern bool ShellExecuteExW(ref ShellExecuteInfo info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, nint bindContext, out nint pidl, uint sfgaoIn, out uint sfgaoOut);
    [DllImport("mpr.dll", CharSet = CharSet.Unicode)] private static extern int WNetGetConnectionW(string local, StringBuilder remote, ref int length);
    [DllImport("mpr.dll", CharSet = CharSet.Unicode)] private static extern int WNetRestoreSingleConnectionW(nint owner, string device, bool useUi);
}
