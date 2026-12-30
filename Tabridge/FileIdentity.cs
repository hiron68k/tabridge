using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Tabridge;

/// <summary>
/// NTFS／ReFS のファイル ID（同じドライブ内で移動・名前変更しても変わらない番号）の取得と、ID から今の場所を探す処理。
/// 管理者権限は要らない。FAT32・exFAT（番号が使い回される）とネットワークは対象外。
/// </summary>
internal static class FileIdentity
{
    /// <summary>ファイルの ID（32桁の16進数）。取れない・対象外のときは null。</summary>
    public static string? Get(string path)
    {
        if (!IsSupported(path)) return null;
        using var file = CreateFile(path, FileReadAttributes, ShareAll, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (file.IsInvalid) return null;
        return GetFileInformationByHandleEx(file, FileIdInfoClass, out var info, Marshal.SizeOf<FileIdInfo>())
            ? $"{info.Low:x16}{info.High:x16}" : null;
    }

    /// <summary>
    /// ID のファイルが、path と同じドライブのどこにあるか。無い（消された・ごみ箱にある・別のドライブへ移した）ときは null。
    /// </summary>
    public static string? Find(string path, string id)
    {
        if (id.Length != 32 || !IsSupported(path)) return null;
        using var volume = CreateFile(Path.GetPathRoot(path)!, FileReadAttributes, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics, IntPtr.Zero);
        if (volume.IsInvalid) return null;

        var descriptor = new FileIdDescriptor
        {
            Size = Marshal.SizeOf<FileIdDescriptor>(),
            Type = ExtendedFileIdType,
            Low = Convert.ToUInt64(id[..16], 16),
            High = Convert.ToUInt64(id[16..], 16),
        };
        using var file = OpenFileById(volume, ref descriptor, FileReadAttributes, ShareAll, IntPtr.Zero, 0);
        if (file.IsInvalid) return null;

        var buffer = new StringBuilder(32768);
        var length = GetFinalPathNameByHandle(file, buffer, buffer.Capacity, 0);
        if (length == 0 || length >= buffer.Capacity) return null;
        var found = buffer.ToString();
        if (found.StartsWith(@"\\?\", StringComparison.Ordinal)) found = found[4..];
        if (found.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase)) return null; // 削除されたものは追わない
        return File.Exists(found) ? found : null;
    }

    private static bool IsSupported(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            if (root is not { Length: 3 } || root[1] != ':') return false;
            var drive = new DriveInfo(root);
            return drive.DriveType != DriveType.Network && drive.IsReady && drive.DriveFormat is "NTFS" or "ReFS";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private const uint FileReadAttributes = 0x80;
    private const uint ShareAll = 7;             // 読み・書き・削除を共有（他の操作の邪魔をしない）
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000; // フォルダーを開くのに要る
    private const int FileIdInfoClass = 18;
    private const int ExtendedFileIdType = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo { public ulong VolumeSerial; public ulong Low; public ulong High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdDescriptor { public int Size; public int Type; public ulong Low; public ulong High; }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out FileIdInfo info, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle OpenFileById(SafeFileHandle volume, ref FileIdDescriptor id, uint access, uint share, IntPtr security, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, int size, int flags);
}
