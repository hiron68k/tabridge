using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Tabridge;

// プレビューペイン（画像と動画のみ）。選択が変わるたびに更新し、動画は選択が外れたら止めて
// ファイルを解放する（再生中のファイルは移動・削除できなくなるため）。
public sealed partial class MainWindow
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico", ".jfif", ".heic", ".avif" };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm", ".mpg", ".mpeg", ".ts", ".3gp" };

    /// <summary>今プレビューに出しているファイルのパス。</summary>
    private string? _previewPath;

    private string? _previewStamp;

    private void UpdatePreview()
    {
        var shown = PreviewPane.Visibility == Visibility.Visible && FileList.SelectedItem is FileEntry { IsDirectory: false } entry ? entry : null;
        var path = shown?.FullPath;
        // 画像は、同じファイルでも中身が変わったら読み直す（動画は書き込み中でも最初に戻さない）
        var stamp = shown is not null && ImageExtensions.Contains(Path.GetExtension(shown.FullPath)) ? $"{shown.Modified:o}|{shown.Size}" : null;
        if (path == _previewPath && stamp == _previewStamp) return;
        _previewPath = path;
        _previewStamp = stamp;

        ClearPreview();
        if (path is null)
        {
            PreviewMessage.Text = "画像・動画を選ぶとここに表示します";
            PreviewMessage.Visibility = Visibility.Visible;
            return;
        }

        var ext = Path.GetExtension(path);
        PreviewCaption.Text = Path.GetFileName(path);
        try
        {
            if (ImageExtensions.Contains(ext))
            {
                // 等倍・拡大で実際のピクセルを見せるため、縮小せずに読み込む。大きさは ImageOpened で分かる
                _imageW = _imageH = 0;
                _frameW = _frameH = 0;
                _zoomFit = true;
                PreviewImage.Source = new BitmapImage { CreateOptions = BitmapCreateOptions.IgnoreImageCache, UriSource = new Uri(path) }; // 同じパスの上書き（回転の保存）後に古い画像が出ないよう、キャッシュを使わない
                PreviewCursorHost.Visibility = Visibility.Visible;
                PreviewImage.Visibility = Visibility.Collapsed; // 大きさが分かるまで出さない（ちらつき防止）
                PreviewZoomBar.Visibility = Visibility.Visible;
                PreviewMessage.Visibility = Visibility.Collapsed;
            }
            else if (VideoExtensions.Contains(ext))
            {
                var player = new MediaPlayer { AutoPlay = _videoAutoPlay, IsMuted = _videoMuted, Volume = _videoVolume, IsLoopingEnabled = _videoRepeat }; // 自動再生は設定で切れる。音は既定でミュート
                player.MediaFailed += (_, args) => DispatcherQueue.TryEnqueue(() =>
                {
                    if (_previewPath != path) return;
                    ClearPreview();
                    PreviewMessage.Text = $"この動画は再生できません（{args.ErrorMessage}）";
                    PreviewMessage.Visibility = Visibility.Visible;
                });
                // 長さと本来の大きさは開いてから分かる（操作パネルの長さ表示と、拡大縮小の基準）
                player.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
                {
                    if (!ReferenceEquals(PreviewVideo.MediaPlayer, player)) return;
                    var session = player.PlaybackSession;
                    (_frameW, _frameH) = ((int)session.NaturalVideoWidth, (int)session.NaturalVideoHeight);
                    _imageW = session.NaturalVideoWidth;
                    _imageH = session.NaturalVideoHeight;
                    // ピクセルが正方形でない動画（webm など）は、表示上の横幅＝幅×ピクセルの縦横比
                    _videoEnc = "";
                    try
                    {
                        if (player.Source is MediaPlaybackItem { VideoTracks.Count: > 0 } item)
                        {
                            var enc = item.VideoTracks[0].GetEncodingProperties();
                            var par = enc.PixelAspectRatio.Denominator > 0 ? (double)enc.PixelAspectRatio.Numerator / enc.PixelAspectRatio.Denominator : 1;
                            _videoEnc = $"{enc.Width}x{enc.Height} par={enc.PixelAspectRatio.Numerator}/{enc.PixelAspectRatio.Denominator} natural={_imageW}x{_imageH}";
                            if (par > 0 && Math.Abs(par - 1) > 0.001 && enc.Width > 0) { _imageW = enc.Width * par; _imageH = enc.Height; }
                        }
                    }
                    catch (Exception ex) { _videoEnc = "enc error: " + ex.Message; }
                    // webm / mkv は、符号化上の大きさと表示サイズ（DisplayWidth/Height）が違うことがある（例 1440x1080 → 表示 1920x1080）
                    if (Path.GetExtension(path).ToLowerInvariant() is ".webm" or ".mkv" && MatroskaInfo.TryRead(path) is { } mk)
                    {
                        _videoEnc += $" mkv={mk.PixelW}x{mk.PixelH} display={mk.DisplayW}x{mk.DisplayH}";
                        if (mk.DisplayW != mk.PixelW || mk.DisplayH != mk.PixelH) { _imageW = mk.DisplayW; _imageH = mk.DisplayH; }
                    }
                    ApplyZoom();
                    PlacePreviewBar();
                    ResumeFromBookmark(path, session);
                });
                player.Source = new MediaPlaybackItem(MediaSource.CreateFromUri(new Uri(path)));
                _videoMode = true;
                _videoPath = path;
                BookmarkStore.Relink(path); // 外で移動・名前変更されたブックマーク済みの動画なら、付け替える（再生位置と栞が引き継がれる）
                _imageW = _imageH = 0;
                _zoomFit = true;
                PreviewVideo.SetMediaPlayer(player);
                // 狭いペインに収まるよう、操作バーを簡素にする
                var controls = PreviewVideo.TransportControls;
                controls.IsCompact = true;
                controls.IsZoomButtonVisible = false;
                controls.IsPlaybackRateButtonVisible = false;
                controls.ShowAndHideAutomatically = false; // 出し入れは操作パネルと同じタイミング（SetPreviewBarShown）
                controls.OpacityTransition ??= new Microsoft.UI.Xaml.ScalarTransition { Duration = TimeSpan.FromSeconds(0.2) };
                // 操作バーはテンプレートが作られてから触れる（初回は Loaded 後）
                controls.Loaded -= TransportControls_Loaded;
                controls.Loaded += TransportControls_Loaded;
                SetupTransport();
                SyncVolumeSlider();
                PreviewVideo.Visibility = Visibility.Visible;
                PreviewZoomBar.Visibility = Visibility.Visible;
                PreviewZoomText.Text = "";
                PreviewSeekRow.Visibility = Visibility.Visible;
                PreviewSeekRow2.Visibility = Visibility.Visible;
                PreviewMessage.Visibility = Visibility.Collapsed;
            }
            else
            {
                PreviewMessage.Text = "プレビューできない種類のファイルです";
                PreviewMessage.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            ClearPreview();
            PreviewMessage.Text = $"表示できません: {ex.Message}";
            PreviewMessage.Visibility = Visibility.Visible;
        }
        PreviewBar.Visibility = PreviewImage.Source is not null || PreviewVideo.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        PlacePreviewBar();
        // マウスで切り替えたときは「マウスが動いた」とみなして1秒出す。それ以外（キーや一覧の操作）は隠す
        if (_barAfterNav) { _barAfterNav = false; PreviewPointerActivity(forced: true); }
        else SetPreviewBarShown(false);
        UpdatePreviewNavButtons();
        UpdateBookmarkButton();
    }

    // 動画の本来の大きさに引きずられてペインからはみ出すので、幅と高さの両方をペインに合わせる
    // （高さを決めないと、縦長の動画は幅から決まる高さがペインを超えて、全体表示でも下がはみ出す）
    private void PreviewHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // 下に置くときは、枠が動画の大きさに引きずられるので、本体の大きさから決める（FitBottomPreview）
        PreviewVideo.Width = Math.Max(0, (_previewBottom ? PreviewAvailable() : e.NewSize.Width) - 16);
        UpdateVideoMaxHeight();
        PreviewCaption.MaxWidth = Math.Max(0, e.NewSize.Width - 48); // パネルの余白ぶん。長い名前は省略
    }

    /// <summary>
    /// 動画の枠の高さ（MaxHeight では効かなかったので Height で固定。横長の動画は元から枠いっぱい）。親（ペイン）は動画の高さに引きずられて伸びるので当てにならず、同じ段にある隣の列（ファイル一覧）の高さを基準にする。
    /// </summary>
    private void UpdateVideoMaxHeight()
        => PreviewVideo.Height = Math.Max(0, (_previewBottom ? PreviewRow.Height.Value - 1 : FileListHost.ActualHeight) - 16);

    // 拡大した映像が操作バーの外（ペインの外）へはみ出さないよう、動画の領域で切り取る
    private void PreviewVideo_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        PreviewVideo.Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        if (_videoMode) { ApplyZoom(); PlacePreviewBar(); }
    }

    private static string FormatDuration(TimeSpan t)
        => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

    /// <summary>表示中の画像・動画を片付けて、ファイルを解放する。</summary>
    private void ClearPreview()
    {
        SaveVideoPosition();   // ブックマーク済みなら、ここまで見た位置を覚える
        BookmarkStore.Flush();
        _videoPath = null;
        PreviewImage.Source = null;
        PreviewImage.Visibility = Visibility.Collapsed;
        ResetRotation();
        PreviewImageBox.Width = PreviewImageBox.Height = double.NaN;
        PreviewCursorHost.Visibility = Visibility.Collapsed;
        PreviewBar.Visibility = Visibility.Collapsed;
        _imageW = _imageH = 0;
        var player = PreviewVideo.MediaPlayer;
        PreviewVideo.SetMediaPlayer(null);
        player?.Dispose();
        PreviewVideo.Visibility = Visibility.Collapsed;
        PreviewCaption.Text = "";
        _videoMode = false;
        ResetVideoCursor();
        PreviewSeekRow.Visibility = Visibility.Collapsed;
        PreviewSeekRow2.Visibility = Visibility.Collapsed;
        ResetVideoTransform();
        UpdateBookmarkButton();
    }

    // ---- 前／次の画像・動画 ----

    private static bool IsMedia(FileEntry e)
        => !e.IsDirectory && (ImageExtensions.Contains(Path.GetExtension(e.FullPath)) || VideoExtensions.Contains(Path.GetExtension(e.FullPath)));

    /// <summary>一覧の中で、いまの選択から dir 方向（-1=前、+1=次）にある、画像・動画のファイル。無ければ null。</summary>
    private FileEntry? AdjacentMedia(int dir)
    {
        if (FileList.ItemsSource is not IList<FileEntry> items || FileList.SelectedItem is not FileEntry current) return null;
        var index = items.IndexOf(current);
        if (index < 0) return null;
        for (var i = index + dir; i >= 0 && i < items.Count; i += dir)
            if (IsMedia(items[i])) return items[i];
        return null;
    }

    private void UpdatePreviewNavButtons()
    {
        PreviewPrevButton.IsEnabled = AdjacentMedia(-1) is not null;
        PreviewNextButton.IsEnabled = AdjacentMedia(+1) is not null;
    }

    /// <summary>前（-1）／次（+1）の画像・動画を選ぶ（一覧の選択も動く。画像・動画以外は飛ばす）。動かせたら true。</summary>
    internal bool NavigatePreview(int dir, bool byMouse = false)
    {
        if (AdjacentMedia(dir) is not { } next) return false;
        _barAfterNav = byMouse;
        FileList.SelectedItem = next;
        FileList.ScrollIntoView(next);
        return true;
    }

    private void PreviewPrev_Click(object sender, RoutedEventArgs e) => NavigatePreview(-1, byMouse: true);
    private void PreviewNext_Click(object sender, RoutedEventArgs e) => NavigatePreview(+1, byMouse: true);

    // ---- ペインの幅 ----

    internal const double MinPreviewWidth = 360; // これより狭いと動画の操作バーの右端が欠ける
    private double _previewWidth = 360;

    private void PreviewResizer_Dragged(double delta)
    {
        var avail = PreviewAvailable();
        var max = Math.Max(MinPreviewWidth, avail - MinListWidth); // 一覧に最低限の幅を残す
        _previewWidth = Math.Clamp(PreviewColumn.ActualWidth - delta, MinPreviewWidth, max); // 左へドラッグ＝広くなる
        PreviewColumn.Width = new GridLength(_previewWidth);
        // ドラッグで決まるのは「幅」ではなく「一覧の右端との間隔」。以降、ウィンドウの大きさが変わってもこの間隔を保つ
        if (avail > 0 && _rowView) _rowListWidth = Math.Max(MinListWidth, avail - _previewWidth);
        else if (avail > 0 && _tileView) _viewerListFrac = Math.Clamp((avail - _previewWidth) / avail, 0.2, 0.8);
        else if (avail > 0) _previewGap = Math.Round(avail - ListRight - _previewWidth);
        ScheduleSave();
    }

    // ---- ウィンドウの大きさに合わせる ----
    // プレビューの左端が、ファイル一覧の右端（4列の幅の合計など）から _previewGap（既定20）だけ空いた所に来るよう、
    // ウィンドウ・ツリー・列幅が変わるたびに幅を決める（最大化／元に戻すも同じ）。
    // 狭いときは最小幅（MinPreviewWidth）で止め、一覧には最低400を残す。境界線をドラッグすると間隔が変わり、
    // 境界線のダブルクリックで既定の20に戻る。

    private double _previewGap = PreviewGap;
    internal const double PreviewGap = 20;
    // 一覧の右端 = 表示中の列の合計 ＋ ヘッダーの左余白12 ＋ 列の間隔 8×（表示中の列の数）（ヘッダーの Padding と ColumnSpacing に合わせる。名前だけなら8を足さない）
    private static double ListContentOffset => 12 + 8 * Math.Max(1, ColumnLayout.Instance.VisibleCount);
    private double ListRight => _rowView
        ? _rowListWidth // アイコン: 中: 一覧の幅は固定（できるだけ狭く。間隔は無し）
        : _tileView
            ? PreviewAvailable() * _viewerListFrac // アイコン: 大: 一覧の幅は割合で決める（間隔は無し）
            : ColumnLayout.Instance.Total + ListContentOffset;

    /// <summary>本体の幅から、ツリーとその境界（10）を引いた、一覧＋プレビューの幅。</summary>
    private double PreviewAvailable() => BodyGrid.ActualWidth - TreeColumn.Width.Value - 10;

    private void AutoFitPreview()
    {
        if (PreviewPane.Visibility != Visibility.Visible) return;
        if (_previewBottom) { FitBottomPreview(); return; }
        var avail = PreviewAvailable();
        if (avail <= 0) return;
        var want = avail - ListRight - (_tileView || _rowView ? 0 : _previewGap);
        var max = Math.Max(MinPreviewWidth, avail - MinListWidth);
        var width = Math.Clamp(want, MinPreviewWidth, max);
        if (Math.Abs(width - _previewWidth) < 0.5 && Math.Abs(PreviewColumn.Width.Value - width) < 0.5) return;
        _previewWidth = width;
        PreviewColumn.Width = new GridLength(width);
    }

    private void BodyGrid_SizeChanged(object sender, SizeChangedEventArgs e) => AutoFitPreview();

    private void PreviewResizer_DoubleClicked()
    {
        _previewGap = PreviewGap;
        _viewerListFrac = DefaultViewerListFrac;
        _rowListWidth = DefaultRowListWidth;
        AutoFitPreview();
        ScheduleSave();
    }
}
