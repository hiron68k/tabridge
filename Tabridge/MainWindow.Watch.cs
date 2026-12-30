using Microsoft.UI.Dispatching;

namespace Tabridge;

// フォルダー変更の自動反映: 表示中のフォルダーを FileSystemWatcher で見張り、外から（エクスプローラー、他のアプリ、
// 自分のコピー処理など）ファイルが増減・変更されたら、一覧を読み直す。
// 読み直しは RefreshKeepingView(onlyIfChanged: true)（スクロール位置と選択は保つ。中身が同じなら何もしない）。
public sealed partial class MainWindow
{
    private FileSystemWatcher? _watcher;
    private string? _watchedPath;
    private DispatcherQueueTimer? _watchTimer;

    /// <summary>連続した変更（大きなファイルの書き込みなど）をまとめるための待ち時間。</summary>
    private static readonly TimeSpan WatchDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>表示中のフォルダーに合わせて見張りを付け替える。「PC」や存在しないパスでは外す。</summary>
    private void UpdateWatcher(string path)
    {
        if (IsPc(path) || !Directory.Exists(path))
        {
            StopWatcher();
            return;
        }
        if (_watcher is not null && string.Equals(_watchedPath, path, StringComparison.OrdinalIgnoreCase)) return;

        StopWatcher();
        try
        {
            var watcher = new FileSystemWatcher(path)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                               | NotifyFilters.Size | NotifyFilters.Attributes,
                IncludeSubdirectories = false,
                InternalBufferSize = 64 * 1024,
            };
            // 通知はスレッドプールで来るので、UI スレッドへ移してからまとめて処理する
            FileSystemEventHandler onChange = (_, _) => DispatcherQueue.TryEnqueue(ScheduleWatchRefresh);
            watcher.Created += onChange;
            watcher.Deleted += onChange;
            watcher.Changed += onChange;
            watcher.Renamed += (_, _) => DispatcherQueue.TryEnqueue(ScheduleWatchRefresh);
            watcher.Error += (_, _) => DispatcherQueue.TryEnqueue(ScheduleWatchRefresh); // 取りこぼし時は読み直す
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
            _watchedPath = path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 見張れないフォルダー（権限なし・一部のネットワーク等）は、自動反映なし（F5 で更新）
            _watcher = null;
            _watchedPath = null;
        }
    }

    private void StopWatcher()
    {
        _watchTimer?.Stop();
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
        }
        _watcher = null;
        _watchedPath = null;
    }

    private void ScheduleWatchRefresh()
    {
        _watchTimer ??= CreateWatchTimer();
        _watchTimer.Stop();
        _watchTimer.Start();
    }

    private DispatcherQueueTimer CreateWatchTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = WatchDelay;
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            // 見張っているフォルダーを今も表示しているときだけ読み直す。名前の編集中は編集が終わるまで待つ
            if (CurrentState is not { } state || !string.Equals(state.Path, _watchedPath, StringComparison.OrdinalIgnoreCase)) return;
            if (_searchText.Length > 0) return; // 検索結果の表示中は、読み直し（＝再検索）をしない
            if (_editing is not null) { timer.Start(); return; }
            RefreshKeepingView(onlyIfChanged: true);
            _ = CheckTreeAsync(force: false); // 表示中のフォルダーの増減は、ツリーにもすぐ出す
        };
        return timer;
    }

    internal string? TestWatchedPath => _watchedPath;
}
