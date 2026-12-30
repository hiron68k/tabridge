using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Playback;

namespace Tabridge;

/// <summary>動画のブックマーク（登録・続きから再生・一覧）。保存は <see cref="BookmarkStore"/>。</summary>
public sealed partial class MainWindow
{
    /// <summary>フォルダータブのパス <c>"BOOKMARKS"</c> が、ブックマークの一覧（仮想のフォルダー。一覧は通常のファイル一覧を使い回す）。</summary>
    internal const string BookmarksPath = "BOOKMARKS";

    internal static bool IsBookmarks(string? path) => string.Equals(path, BookmarksPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>実在のフォルダーではない表示（「PC」とブックマーク）。コピー・貼り付け・ドロップなどの対象外。</summary>
    internal static bool IsVirtualView(string? path) => IsPc(path) || IsBookmarks(path);

    /// <summary>いま動画プレビューに出しているファイル（ブックマークの登録・再生位置の保存に使う）。</summary>
    private string? _videoPath;

    private int _bookmarkTicks;

    // ---- 一覧 ----

    /// <summary>ブックマークの一覧を作る。見つからなくなったものは先に外す（移動・削除への追従。外付けなど接続されていないものは残す）。</summary>
    private static List<FileEntry> LoadBookmarkEntries(SortOrder order, out string? error)
    {
        var pruned = BookmarkStore.PruneMissing(out var found);
        var notes = new List<string>();
        if (found > 0) notes.Add($"移動されたファイルのブックマークを {found} 件付け替えました");
        if (pruned > 0) notes.Add($"見つからないブックマークを {pruned} 件外しました");
        error = notes.Count > 0 ? string.Join("　", notes) : null;

        var list = new List<FileEntry>();
        foreach (var b in BookmarkStore.Snapshot())
        {
            var folder = Path.GetDirectoryName(b.Path) ?? "";
            long size = 0;
            var modified = DateTime.MinValue;
            DateTime created = DateTime.MinValue, accessed = DateTime.MinValue;
            var present = File.Exists(b.Path);
            if (present)
            {
                var fi = new FileInfo(b.Path);
                size = fi.Length;
                modified = fi.LastWriteTime;
                created = fi.CreationTime;
                accessed = fi.LastAccessTime;
            }
            list.Add(new FileEntry
            {
                Name = Path.GetFileName(b.Path),
                FullPath = b.Path,
                IsDirectory = false,
                Modified = modified,
                Created = created,
                Accessed = accessed,
                Size = size,
                // 狭い列でも見えるよう、位置（と、接続されていないこと）を先に
                Location = $"{(present ? "" : "（接続されていません）")}▶ {BookmarkPositionText(b)}　{folder}",
            });
        }
        FileSorter.Sort(list, order);
        return list;
    }

    private static string BookmarkPositionText(Bookmark b)
        => b.Position < 1 ? "最初から" : b.Duration > 0
            ? $"{FormatDuration(TimeSpan.FromSeconds(b.Position))} / {FormatDuration(TimeSpan.FromSeconds(b.Duration))}"
            : FormatDuration(TimeSpan.FromSeconds(b.Position));

    /// <summary>ブックマーク一覧が表示中なら、読み直して反映する（登録・解除・再生位置の変化のあと）。</summary>
    private void RefreshBookmarksViewIfShown()
    {
        if (CurrentState is { } s && IsBookmarks(s.Path)) RefreshKeepingView(onlyIfChanged: false);
    }

    // ---- 登録・解除 ----

    private void PreviewBookmark_Click(object sender, RoutedEventArgs e) => ToggleBookmark();

    /// <summary>表示中の動画のブックマークを付ける／外す（ボタン・Ctrl+D）。付けた時点の再生位置を覚える。</summary>
    internal bool ToggleBookmark()
    {
        if (!_videoMode || _videoPath is null) return false;
        var session = PreviewVideo.MediaPlayer?.PlaybackSession;
        var pos = session?.Position.TotalSeconds ?? 0;
        var dur = session?.NaturalDuration.TotalSeconds ?? 0;
        var added = BookmarkStore.Toggle(_videoPath, pos, dur);
        StatusText.Text = added ? $"ブックマークしました（{Path.GetFileName(_videoPath)}）" : $"ブックマークを外しました（{Path.GetFileName(_videoPath)}）";
        UpdateBookmarkButton();
        RefreshBookmarksViewIfShown();
        return true;
    }

    /// <summary>栞の形（フォントに無いので自前）。登録済みは塗りつぶし、未登録は枠だけ（外形＋内側の穴を EvenOdd で抜く）。</summary>
    private static Microsoft.UI.Xaml.Media.Geometry BookmarkShape(bool filled)
        => (Microsoft.UI.Xaml.Media.Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Microsoft.UI.Xaml.Media.Geometry),
            filled ? "F1 M3,1 H13 V15 L8,11 L3,15 Z" : "F0 M3,1 H13 V15 L8,11 L3,15 Z M4.6,2.6 V12.1 L8,9.4 L11.4,12.1 V2.6 Z");

    private void UpdateBookmarkButton()
    {
        var on = _videoPath is not null && BookmarkStore.Contains(_videoPath);
        PreviewBookmarkButton.Content = new Microsoft.UI.Xaml.Controls.PathIcon { Data = BookmarkShape(on) };   // 塗りの栞／枠の栞
        PreviewBookmarkButton.Visibility = _videoMode ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>ブックマーク一覧で選んだ項目を外す（Delete キー。ファイル自体は消さない）。</summary>
    private bool RemoveSelectedBookmarks()
    {
        var targets = FileList.SelectedItems.OfType<FileEntry>().Select(x => x.FullPath).ToList();
        if (targets.Count == 0) return false;
        foreach (var p in targets) BookmarkStore.Remove(p);
        StatusText.Text = $"{targets.Count} 件のブックマークを外しました（ファイルは消していません）";
        UpdateBookmarkButton();
        RefreshKeepingView(onlyIfChanged: false);
        return true;
    }

    // ---- 再生位置の記録・続きから再生 ----

    /// <summary>動画を開けたとき、ブックマーク済みなら前回の位置から始める（先頭・終わりに近いときは最初から）。</summary>
    private void ResumeFromBookmark(string path, MediaPlaybackSession session)
    {
        if (BookmarkStore.Get(path) is not { Position: >= 3 } b) return;
        var dur = session.NaturalDuration.TotalSeconds;
        if (dur > 0 && b.Position > dur - 3) return;
        session.Position = TimeSpan.FromSeconds(b.Position);
        StatusText.Text = $"続きから再生します（{FormatDuration(TimeSpan.FromSeconds(b.Position))}）";
    }

    /// <summary>今の再生位置をブックマークへ覚える。終わりまで見たなら次は最初から。</summary>
    private void SaveVideoPosition()
    {
        if (!_videoMode || _videoPath is null || PreviewVideo.MediaPlayer?.PlaybackSession is not { } s) return;
        var dur = s.NaturalDuration.TotalSeconds;
        var pos = s.Position.TotalSeconds;
        if (dur > 0 && pos > dur - 3) pos = 0;
        BookmarkStore.SetPosition(_videoPath, pos, dur);
    }

    /// <summary>250ms のタイマーから。再生中は約5秒ごとに位置を覚え、ディスクへもまとめて書く。</summary>
    private void BookmarkTick()
    {
        if (!_videoMode || _videoPath is null || ++_bookmarkTicks < 20) return;
        _bookmarkTicks = 0;
        if (PreviewVideo.MediaPlayer?.PlaybackSession.PlaybackState != MediaPlaybackState.Playing) return;
        SaveVideoPosition();
        BookmarkStore.Flush();
    }

    // ---- 移動・名前変更への追従 ----

    /// <summary>アプリ内の移動・名前変更のあと、ブックマークのパスを付け替える。</summary>
    internal void BookmarkMoved(string from, string to)
    {
        if (BookmarkStore.Moved(from, to) > 0 && _videoPath is not null && string.Equals(_videoPath, from, StringComparison.OrdinalIgnoreCase))
            _videoPath = to;
    }

    // ---- テストモード ----

    internal object TestBookmarkState() => new
    {
        videoPath = _videoPath,
        starOn = _videoPath is not null && BookmarkStore.Contains(_videoPath),
        starVisible = PreviewBookmarkButton.Visibility == Visibility.Visible,
        items = BookmarkStore.Snapshot().Select(b => new { b.Path, b.Position, b.Duration }).ToList(),
        view = CurrentState is { } s && IsBookmarks(s.Path),
    };
}
