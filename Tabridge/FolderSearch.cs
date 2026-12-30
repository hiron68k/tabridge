using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Tabridge;

/// <summary>
/// フォルダー以下の名前の検索。フォルダーごとに読み、複数のスレッドで分担する（SSD では数倍速い）。
/// HDD は並列にすると読み取り位置が散って速くならないので1本。隠し項目（HiddenItems）は除く（中も辿らない）。
/// </summary>
internal static class FolderSearch
{
    /// <summary>
    /// root 以下から名前に text を含むもの（* と ? はワイルドカード）を探し、見つかるたびに found を呼ぶ
    /// （複数のスレッドから同時に呼ばれる）。found が false を返したら打ち切る。
    /// root が読めないなどの失敗は例外。下の階層の読めないフォルダーは飛ばす。
    /// </summary>
    public static void Run(string root, string text, int degree, Func<FileEntry, bool> found, CancellationToken token, bool showHidden = false)
    {
        var expression = FileSystemName.TranslateWin32Expression("*" + text + "*");
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = 0, // 隠し項目は下で判定する（「両方付くものだけ除く」は指定できないため）
            ReturnSpecialDirectories = false,
        };

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var folders = new BlockingCollection<string>();
        folders.Add(root);
        var pending = 1;            // 読み終わっていないフォルダーの数
        Exception? failure = null;

        void Scan(string folder)
        {
            string? location = null;    // 見つかった項目があるときだけ作る
            var entries = new FileSystemEnumerable<bool>(folder, (ref FileSystemEntry e) =>
            {
                stop.Token.ThrowIfCancellationRequested();
                if (HiddenItems.IsSkipped(e.Attributes, showHidden)) return false;
                if (e.IsDirectory)
                {
                    Interlocked.Increment(ref pending);
                    folders.Add(e.ToFullPath());
                }
                if (!FileSystemName.MatchesWin32Expression(expression, e.FileName, ignoreCase: true)) return false;
                if (location is null)
                {
                    location = Path.GetRelativePath(root, folder);
                    if (location == ".") location = "";
                }
                var item = new FileEntry
                {
                    Name = e.FileName.ToString(),
                    FullPath = e.ToFullPath(),
                    IsDirectory = e.IsDirectory,
                    IsHidden = (e.Attributes & FileAttributes.Hidden) != 0,
                    Location = location,
                    Modified = e.LastWriteTimeUtc.LocalDateTime,
                    Created = e.CreationTimeUtc.LocalDateTime,
                    Accessed = e.LastAccessTimeUtc.LocalDateTime,
                    Size = e.IsDirectory ? 0 : e.Length,
                };
                if (!found(item)) stop.Cancel();
                return true;
            }, options);
            foreach (var _ in entries) { }
        }

        void Work()
        {
            try
            {
                foreach (var folder in folders.GetConsumingEnumerable(stop.Token))
                {
                    try { Scan(folder); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                        if (folder == root) failure = ex;
                    }
                    if (Interlocked.Decrement(ref pending) == 0) folders.CompleteAdding();
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                // スレッドから例外を漏らすとアプリが落ちる。呼び出し元へ渡す
                failure = ex;
                stop.Cancel();
            }
        }

        var helpers = Enumerable.Range(1, Math.Max(degree, 1) - 1)
            .Select(_ => new Thread(Work) { IsBackground = true, Name = "FolderSearch" })
            .ToList();
        helpers.ForEach(t => t.Start());
        Work();
        helpers.ForEach(t => t.Join());

        token.ThrowIfCancellationRequested();
        if (failure is not null) throw failure;
    }

    /// <summary>フォルダーがある場所に合わせた並列数。SSD=8、HDD=1、分からない（ネットワーク等）=4。</summary>
    public static int DegreeFor(string path)
    {
        if (Path.GetPathRoot(path) is not { Length: >= 2 } root || root[1] != ':') return 4;
        return HasSeekPenalty(root[0]) switch { true => 1, false => 8, null => 4 };
    }

    // ドライブに「ヘッドの移動の待ち」があるか（HDD なら true）。管理者権限は不要。分からなければ null
    private static bool? HasSeekPenalty(char drive)
    {
        using var handle = CreateFileW($@"\\.\{drive}:", 0, 3 /* 読み書き共有 */, 0, 3 /* OPEN_EXISTING */, 0, 0);
        if (handle.IsInvalid) return null;
        var query = new StoragePropertyQuery { PropertyId = 7 /* StorageDeviceSeekPenaltyProperty */ };
        return DeviceIoControl(handle, 0x002D1400 /* IOCTL_STORAGE_QUERY_PROPERTY */, ref query, Marshal.SizeOf<StoragePropertyQuery>(),
            out var answer, Marshal.SizeOf<SeekPenaltyDescriptor>(), out _, 0)
            ? answer.IncursSeekPenalty != 0
            : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StoragePropertyQuery { public int PropertyId; public int QueryType; public int Additional; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SeekPenaltyDescriptor { public int Version; public int Size; public byte IncursSeekPenalty; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, ref StoragePropertyQuery input, int inputSize,
        out SeekPenaltyDescriptor output, int outputSize, out int returned, nint overlapped);
}
