namespace Tabridge;

// 右クリックメニューの「サイズを計算」: 選択した項目（なければ今のフォルダー）の合計サイズを、
// バックグラウンドで数えてステータスバーに出す。フォルダーは中身を再帰的に数える（隠し・システムも含む。
// ジャンクション等のリパースポイントは辿らない＝ループと二重計上を避ける）。
// 数えている間は「計算中… N 個のファイル ○○」と進み具合を出す。別のフォルダーへ移動したり、もう一度計算を始めたら中断する。
public sealed partial class MainWindow
{
    internal const uint CalcSizeCommandId = 0x8000; // ShellMenu の IdLast（0x7FFF）より大きい

    internal string TestCurrentPath() => CurrentState?.Path ?? "";

    private CancellationTokenSource? _sizeCts;

    // 計算の開始時と別のフォルダーに移ったら true（UI スレッドで立て、計算スレッドが読む。計算スレッドから UI の要素には触れない）
    private bool _sizeLeft;

    /// <summary>フォルダー移動のたびに呼ぶ。計算中なら、結果は捨てて中断する。</summary>
    private void NotifySizeNavigated(string? path)
    {
        if (_sizeCts is null || path == _sizePath) return;
        Volatile.Write(ref _sizeLeft, true);
    }

    private string? _sizePath;

    private readonly record struct SizeResult(long Bytes, long Files, long Folders, bool Completed);

    internal async Task CalculateSizeAsync(IReadOnlyList<string> paths)
    {
        _sizeCts?.Cancel();
        var cts = _sizeCts = new CancellationTokenSource();
        var token = cts.Token;
        var startPath = CurrentState?.Path;
        Volatile.Write(ref _sizeLeft, false);
        _sizePath = startPath;
        string label;
        if (paths.Count == 1)
        {
            var name = Path.GetFileName(paths[0].TrimEnd('\\', '/'));
            label = $"「{(name.Length > 0 ? name : paths[0])}」";
        }
        else label = $"選択した {paths.Count} 個";

        long bytes = 0, files = 0, folders = 0;
        var progress = new DispatcherTimerLite(DispatcherQueue, TimeSpan.FromMilliseconds(250), () =>
        {
            if (cts != _sizeCts) return; // 新しい計算に置き換わった後は書かない（結果を上書きしてしまう）
            StatusText.Text = $"{label}のサイズを計算中… {Interlocked.Read(ref files):N0} 個のファイル　{FileEntry.FormatSize(Interlocked.Read(ref bytes))}";
        });
        StatusText.Text = $"{label}のサイズを計算中…";
        progress.Start();
        var completed = true;
        string? firstError = null;
        try
        {
            await Task.Run(() =>
            {
                foreach (var path in paths)
                {
                    if (token.IsCancellationRequested) { completed = false; return; }
                    var before = Interlocked.Read(ref bytes);
                    try
                    {
                        if (Directory.Exists(path))
                        {
                            Interlocked.Increment(ref folders);
                            var options = new EnumerationOptions
                            {
                                RecurseSubdirectories = true,
                                IgnoreInaccessible = true,
                                AttributesToSkip = FileAttributes.ReparsePoint, // 隠し・システムは数える
                                ReturnSpecialDirectories = false,
                            };
                            foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
                            {
                                if (token.IsCancellationRequested || Volatile.Read(ref _sizeLeft)) { completed = false; return; }
                                if (info is FileInfo fi)
                                {
                                    Interlocked.Add(ref bytes, fi.Length);
                                    Interlocked.Increment(ref files);
                                }
                                else Interlocked.Increment(ref folders);
                            }
                        }
                        else if (File.Exists(path))
                        {
                            Interlocked.Add(ref bytes, new FileInfo(path).Length);
                            Interlocked.Increment(ref files);
                        }
                    }
                    catch (Exception ex) { firstError ??= ex.GetType().Name + ": " + ex.Message; /* 読めないものは数えない */ }
                    // このフォルダー1つ分が数え終わったら、一覧の該当の行のサイズ列に出す
                    if (Directory.Exists(path) && !token.IsCancellationRequested && !Volatile.Read(ref _sizeLeft))
                    {
                        var size = Interlocked.Read(ref bytes) - before;
                        DispatcherQueue.TryEnqueue(() => ShowFolderSize(path, size, cts));
                    }
                }
            }, token);
        }
        catch (OperationCanceledException) { completed = false; }
        finally { progress.Stop(); }

        if (cts != _sizeCts) return; // 後から始めた計算が引き継ぐ
        if (!completed) { if (CurrentState?.Path != startPath) return; StatusText.Text = $"{label}のサイズの計算を中断しました"; return; }
        var subFolders = Math.Max(0, folders - paths.Count(Directory.Exists));
        StatusText.Text = $"{label}: {FileEntry.FormatSize(bytes)}（{bytes:N0} バイト）　{files:N0} 個のファイル、{subFolders:N0} 個のフォルダー{(firstError is null ? "" : "　[" + firstError + "]")}";
    }

    /// <summary>計算したフォルダーの合計サイズを、一覧の該当の行（今の一覧に出ていれば）のサイズ列へ出す。</summary>
    private void ShowFolderSize(string path, long size, CancellationTokenSource cts)
    {
        if (cts != _sizeCts || FileList.ItemsSource is not IEnumerable<FileEntry> entries) return;
        var entry = entries.FirstOrDefault(e => e.IsDirectory && string.Equals(e.FullPath, path, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return;
        entry.FolderSize = size;
        if (CurrentState is { } state) state.FolderSizes[path] = (size, entry.Modified);
    }

    /// <summary>UI スレッドで一定間隔に動く小さなタイマー（進み具合の表示用）。</summary>
    private sealed class DispatcherTimerLite
    {
        private readonly Microsoft.UI.Xaml.DispatcherTimer _timer = new();

        public DispatcherTimerLite(Microsoft.UI.Dispatching.DispatcherQueue queue, TimeSpan interval, Action tick)
        {
            _timer.Interval = interval;
            _timer.Tick += (_, _) => tick();
        }

        public void Start() => _timer.Start();
        public void Stop() => _timer.Stop();
    }
}
