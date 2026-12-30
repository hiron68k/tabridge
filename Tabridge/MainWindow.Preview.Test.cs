using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Tabridge;

// プレビューのテストモード用（状態の取得と命令）。
public sealed partial class MainWindow
{
    // ---- テストモード用 ----

    internal object TestPreviewState() => new
    {
        imageSize = new[] { _imageW, _imageH },
        zoom = _zoom,
        fit = _zoomFit,
        shown = PreviewImage.Visibility == Visibility.Visible ? new[] { PreviewImage.Width, PreviewImage.Height } : null,
        rotate = new { flip = _flip, rot = _rot, box = new[] { PreviewImageBox.ActualWidth, PreviewImageBox.ActualHeight }, imgRot = PreviewImageTransform.Rotation, imgSx = PreviewImageTransform.ScaleX, vidRot = _videoTransform?.Rotation, vidSx = _videoTransform?.ScaleX, saveEnabled = CanSaveRotated(), buttonW = PreviewRotateButton.ActualWidth, zoomBarW = PreviewZoomBar.ActualWidth },
        scroll = new[] { PreviewScroll.HorizontalOffset, PreviewScroll.VerticalOffset },
        viewport = new[] { PreviewScroll.ViewportWidth, PreviewScroll.ViewportHeight },
        zoomText = PreviewZoomText.Text,
        bar = PreviewBar.Visibility == Visibility.Visible,
        zoomBar = PreviewZoomBar.Visibility == Visibility.Visible,
        prevEnabled = PreviewPrevButton.IsEnabled,
        nextEnabled = PreviewNextButton.IsEnabled,
        width = PreviewColumn.ActualWidth,
        bottom = _previewBottom,
        paneSize = new[] { PreviewPane.ActualWidth, PreviewPane.ActualHeight },
        listSize = new[] { FileListHost.ActualWidth, FileListHost.ActualHeight },
        bottomRatio = _previewBottomRatio,
        previewGap = _previewGap,
        listRight = ListRight,
        cursor = _cursorKind,
        cursorHidden = _videoCursorHidden,
        blankLoads = LoadCursor(103) is not null,
        volume = new { hooked = _volumeButton is not null, sliderHost = _volumeSliderHost, slider = _volumeSlider?.Value, sliderWidth = _volumeSlider?.ActualWidth, volume = PreviewVideo.MediaPlayer?.Volume, playing = PreviewVideo.MediaPlayer?.PlaybackSession.PlaybackState.ToString(), muted = PreviewVideo.MediaPlayer?.IsMuted, tooltip = _volumeButton is null ? null : TooltipText(_volumeButton) },
        videoTooltips = PreviewVideo.Visibility == Visibility.Visible ? TransportButtons().Select(b => $"{b.Name}={TooltipText(b)}").ToArray() : null,
        video = new { repeat = _videoRepeat, looping = PreviewVideo.MediaPlayer?.IsLoopingEnabled, repeatOn = PreviewRepeatButton.Background is Microsoft.UI.Xaml.Media.SolidColorBrush, playGlyph = PreviewPlayButton.Content?.ToString() == "\uE769" ? "pause" : "play", playHidden = TransportButtons().Where(b => b.Name is "PlayPauseButton" or "PlayPauseButtonOnLeft").Select(b => b.Width).ToArray(), seekRow = PreviewSeekRow.Visibility == Visibility.Visible, seekRowW = PreviewSeekRow.ActualWidth, repeatBtnW = PreviewRepeatButton.ActualWidth, paneW = PreviewPane.ActualWidth, positionSec = PreviewVideo.MediaPlayer?.PlaybackSession.Position.TotalSeconds, timeHost = _timeHost, pos = _posText?.Text, dur = _durText?.Text, enc = _videoEnc, ctlTop = _videoMode ? VideoControlsTop() : 0, sx = _videoTransform?.ScaleX, sy = _videoTransform?.ScaleY, stretch = PreviewVideo.Stretch.ToString(), ctlMargin = PreviewVideo.TransportControls.Margin.Bottom, barRect = new[] { PreviewBar.Margin.Left, PreviewBar.ActualWidth, PreviewBar.ActualHeight, PreviewBar.Margin.Bottom }, controlsShown = PreviewVideo.TransportControls.Opacity > 0.5 && PreviewVideo.TransportControls.IsHitTestVisible, mode = _videoMode, scale = _videoScale, tx = _videoTx, ty = _videoTy, presenter = _videoTransform is not null, caption = PreviewCaption.Text, cast = TransportButtons().Where(b => b.Name is "CastButton").Select(b => b.Visibility.ToString()).ToArray(), size = new[] { PreviewVideo.ActualWidth, PreviewVideo.ActualHeight }, maxH = PreviewVideo.Height, listHostH = FileListHost.ActualHeight, paneH = PreviewPane.ActualHeight, bodyH = FolderTree.ActualHeight, clip = PreviewVideo.Clip is not null },
        barShown = PreviewBar.Opacity > 0.5 && PreviewBar.IsHitTestVisible,
        barAlign = PreviewBar.VerticalAlignment.ToString(),
        barOverlaps = Microsoft.UI.Xaml.Controls.Grid.GetRow(PreviewBar) == 0,
        cursorLoads = new[] { LoadCursor(101) is not null, LoadCursor(102) is not null },
    };

    private int _testPointerX;

    internal string TestPreviewCommand(string action, double value)
    {
        switch (action)
        {
            case "bar-move": PreviewPointerActivity(new Windows.Foundation.Point(++_testPointerX, 10)); break;   // ペインの中でマウスが動いた（毎回違う位置）
            case "bar-still": PreviewPointerActivity(new Windows.Foundation.Point(_testPointerX, 10)); break;     // 動いていないのに来る PointerMoved（同じ位置）
            case "bar-leave": PreviewPointerLeft(); break;          // ペインの外へ出た
            case "bar-over": _overBar = true; _barTimer.Stop(); SetPreviewBarShown(true); break;   // パネルの上に乗った
            case "bar-off": _overBar = false; _barTimer.Stop(); _barTimer.Start(); break;           // パネルから降りた
            case "video-wheel": HandleVideoWheel((int)value, false, PreviewVideo.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(10, 10))); break;
            case "video-wheel-ctrl": HandleVideoWheel((int)value, true, PreviewVideo.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(10, 10))); break;
            case "repeat-toggle": SetRepeat(!_videoRepeat); break;
            case "frame-back": StepFrame(-1); break;
            case "frame-forward": StepFrame(+1); break;
            case "seek-back": SeekVideo(-1); break;
            case "seek-forward": SeekVideo(+1); break;
            case "seek-back-mid": SeekVideo(-1, 1); break;
            case "seek-forward-mid": SeekVideo(+1, 1); break;
            case "seek-back-large": SeekVideo(-1, 2); break;
            case "seek-forward-large": SeekVideo(+1, 2); break;
            case "video-click": TogglePlayback(); break;               // 映像を左クリック
            case "mute-toggle": ToggleMute(); break;                  // スピーカーのクリック
            case "volume-set": if (_volumeSlider is not null) _volumeSlider.Value = value; break;   // スライダーを動かした
            case "fit":
            case "middle-click": FitPreview(); break;   // 中クリックと同じ処理
            case "actual": ZoomTo(1, ViewCenter()); break;
            case "in": ZoomStep(+1, ViewCenter()); break;
            case "out": ZoomStep(-1, ViewCenter()); break;
            case "wheel": ZoomStep(value > 0 ? +1 : -1, new Windows.Foundation.Point(10, 10)); break; // ビューポート左上寄りで拡大
            case "next": return NavigatePreview(+1) ? "moved" : "none";
            case "prev": return NavigatePreview(-1) ? "moved" : "none";
            case "video-pointer": VideoPointerMoved(new Windows.Foundation.Point(value, 40)); break;   // 動画の上のマウス移動（x。y=40）
            case "video-pointer-low": VideoPointerMoved(new Windows.Foundation.Point(value, VideoControlsTop() + 10)); break;   // 操作バー・パネルの高さにマウスがある
            case "video-leave": VideoPointerLeft(); break;                                             // 枠の外へ出た
            case "video-cursor-fire": _cursorHideTimer.Stop(); HideVideoCursorIfIdle(); break;       // 1秒待たずに「止まった」扱い
            case "cursor-left": if (_videoMode) UpdateVideoCursor(new Windows.Foundation.Point(0, 10)); else UpdatePreviewCursor(0); break;                                 // 左端にカーソルがあるとき
            case "cursor-right": if (_videoMode) UpdateVideoCursor(new Windows.Foundation.Point(PreviewVideo.ActualWidth, 10)); else UpdatePreviewCursor(PreviewScroll.ActualWidth); break;        // 右端
            case "click-left": NavigatePreview(-1, byMouse: true); break;   // クリックの判定（左半分）と同じ結果
            case "click-right": NavigatePreview(+1, byMouse: true); break;
            case "pan": if (_videoMode) PanVideo(value, value); else PreviewScroll.ChangeView(value, value, null, true); break;
            case "resize": if (_previewBottom) PreviewBottomResizer_Dragged(value); else PreviewResizer_Dragged(value); break;
            case "resizer-double": if (_previewBottom) PreviewBottomResizer_DoubleClicked(); else PreviewResizer_DoubleClicked(); break;   // 境界線のダブルクリック（自動に戻す）
            default: return "unknown";
        }
        return "ok";
    }
}
