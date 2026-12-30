using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Tabridge;

// プレビュー: 操作パネル（ファイル名・ボタン）の出し入れ。
public sealed partial class MainWindow
{
    // ---- 操作パネルの出し入れ ----
    // マウスがペインの中で動いている間は出し、止まって1秒たつかペインの外へ出たら消す。パネルの上にある間は出しっぱなし。

    private readonly Microsoft.UI.Xaml.DispatcherTimer _barTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _overBar;
    private bool _barAfterNav; // マウス（クリック・ボタン）で画像を切り替えた直後

    private void InitPreviewBar()
    {
        _barTimer.Tick += (_, _) => { _barTimer.Stop(); if (!_overBar && !PointerIsOverBar()) SetPreviewBarShown(false); };
        // 子（画像・動画の操作バー）が処理済みにしても受け取る
        PreviewPane.AddHandler(UIElement.PointerMovedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(
            (_, e) => PreviewPointerActivity(e.GetCurrentPoint(PreviewPane).Position)), true);
        PreviewPane.PointerExited += (_, _) => PreviewPointerLeft();
        PreviewBar.SizeChanged += (_, _) => { if (_videoMode) PlacePreviewBar(); };
        PreviewBar.PointerEntered += (_, _) => { _overBar = true; _barTimer.Stop(); SetPreviewBarShown(true); };
        PreviewBar.PointerExited += (_, _) => { _overBar = false; _barTimer.Stop(); _barTimer.Start(); };
    }

    private void SetPreviewBarShown(bool shown)
    {
        PreviewBar.Opacity = shown ? 1 : 0;
        PreviewBar.IsHitTestVisible = shown; // 消えている間は、下の画像のクリックを邪魔しない
        if (!shown) _overBar = false;
        // 動画の操作バーも同じタイミングで出し入れする（標準の自動表示／非表示は使わない）
        if (_videoMode)
        {
            var c = PreviewVideo.TransportControls;
            c.Opacity = shown ? 1 : 0;
            c.IsHitTestVisible = shown;
        }
    }

    /// <summary>動画の操作バーがある帯（映像の下端）。この上にマウスがあるうちは、パネルも出しておく。</summary>
    private const double VideoControlsZone = 90;

    /// <summary>動画の操作帯（シークバー＋操作パネル）の上端（PreviewVideo 内の座標）。これより下では、前／次のクリックや拡大のドラッグ・ホイールをしない。</summary>
    private double VideoControlsTop()
    {
        var h = PreviewVideo.ActualHeight;
        if (ControlPanel() is { ActualWidth: > 0 } panel)
            return panel.TransformToVisual(PreviewVideo).TransformPoint(new Windows.Foundation.Point(0, 0)).Y - 2;
        return h - VideoControlsZone;
    }

    private Windows.Foundation.Point? _lastPointer;

    /// <summary>最後に分かっているマウスの位置が、パネルの範囲内か。パネルがマウスの下に後から出た場合は PointerEntered が来ないことがあるので、座標でも確かめる。</summary>
    private bool PointerIsOverBar()
    {
        if (_lastPointer is not { } p || PreviewBar.ActualWidth <= 0) return false;
        var bounds = PreviewBar.TransformToVisual(PreviewPane).TransformBounds(new Windows.Foundation.Rect(0, 0, PreviewBar.ActualWidth, PreviewBar.ActualHeight));
        if (bounds.Contains(p)) return true;
        if (_videoMode && PreviewVideo.ActualHeight > 0)
        {
            var top = VideoControlsTop();
            var zone = PreviewVideo.TransformToVisual(PreviewPane).TransformBounds(new Windows.Foundation.Rect(
                0, top, PreviewVideo.ActualWidth, Math.Max(0, PreviewVideo.ActualHeight - top)));
            return zone.Contains(p);
        }
        return false;
    }

    /// <summary>
    /// ペインの中でマウスが動いた。位置が前回と同じイベントは無視する: パネルが消えると、マウスの下にある要素が
    /// 入れ替わるため、動いていなくても PointerMoved が1回来て、パネルがすぐ出直してしまう。
    /// </summary>
    private void PreviewPointerActivity(Windows.Foundation.Point pos)
    {
        if (_lastPointer is { } last && Math.Abs(last.X - pos.X) < 1 && Math.Abs(last.Y - pos.Y) < 1) return;
        _lastPointer = pos;
        PreviewPointerActivity(forced: true);
    }

    private void PreviewPointerActivity(bool forced)
    {
        if (PreviewBar.Visibility != Visibility.Visible) return;
        SetPreviewBarShown(true);
        _barTimer.Stop();
        if (!_overBar) _barTimer.Start();
    }

    private void PreviewPointerLeft()
    {
        _lastPointer = null; // 戻ってきたら、同じ位置でも「動いた」とみなす
        VideoPointerLeft();
        _barTimer.Stop();
        SetPreviewBarShown(false);
    }
}
