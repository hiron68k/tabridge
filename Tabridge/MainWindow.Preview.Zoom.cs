using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Tabridge;

// プレビュー: 画像・動画の拡大縮小、移動、ホイール、画像のドラッグとクリック（前／次）。
public sealed partial class MainWindow
{
    // ---- 画像の拡大縮小 ----
    // 倍率は「画像1ピクセル＝画面1ピクセル」を 1.0 とする。_zoomFit のときはペインいっぱいに収まる倍率（小さい画像は拡大する）。

    private const double MinZoom = 0.05, MaxZoom = 16;
    private double _imageW, _imageH;   // 画像の本来のピクセル数
    private double _zoom = 1;          // 現在の倍率
    private bool _zoomFit = true;      // ペインに合わせて全体表示

    private double RasterScale => Root.XamlRoot?.RasterizationScale ?? 1;

    private void PreviewImage_ImageOpened(object sender, RoutedEventArgs e)
    {
        if (PreviewImage.Source is not BitmapImage bmp) return;
        _imageW = bmp.PixelWidth;
        _imageH = bmp.PixelHeight;
        PreviewImage.Visibility = Visibility.Visible;
        ApplyZoom();
    }

    private void PreviewScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_zoomFit) ApplyZoom();
    }

    // 動画は ScrollViewer ではなく、映像の表示部（MediaPlayerPresenter）の変形（拡大＋平行移動）で拡大縮小する。
    // 操作バーは動かさず、はみ出しは PreviewVideo.Clip で切る。_zoom は画像と同じ「映像1ピクセル＝画面1ピクセルが1.0」。
    private bool _videoMode;
    private string _videoEnc = "";   // 診断用: 符号化上の大きさとピクセル縦横比
    private double _videoScale = 1, _videoTx, _videoTy;   // 全体表示（Uniform）に対する拡大率と、中心からのずれ（DIP）
    private Microsoft.UI.Xaml.Media.CompositeTransform? _videoTransform;

    private Microsoft.UI.Xaml.Media.CompositeTransform? VideoTransform()
    {
        if (_videoTransform is not null) return _videoTransform;
        var stack = new Stack<DependencyObject>();
        stack.Push(PreviewVideo);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            var n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < n; i++)
            {
                var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i);
                if (child is Microsoft.UI.Xaml.Controls.MediaPlayerPresenter presenter)
                {
                    presenter.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
                    return _videoTransform = (Microsoft.UI.Xaml.Media.CompositeTransform)(presenter.RenderTransform = new Microsoft.UI.Xaml.Media.CompositeTransform());
                }
                stack.Push(child);
            }
        }
        return null;
    }

    private void ResetVideoTransform()
    {
        _videoScale = 1; _videoTx = _videoTy = 0;
        if (_videoTransform is { } t) { t.ScaleX = t.ScaleY = 1; t.TranslateX = t.TranslateY = 0; t.Rotation = 0; }
    }

    private void ApplyVideoZoom(Windows.Foundation.Point? anchor)
    {
        double w = PreviewVideo.ActualWidth, h = PreviewVideo.ActualHeight;
        if (_imageW <= 0 || w <= 0 || h <= 0) return;
        var fit = FitScale();                       // 全体表示の倍率（Uniform）
        if (_zoomFit) _zoom = fit;
        _zoom = Math.Clamp(_zoom, MinZoom, MaxZoom);
        var s = _zoom / fit;
        if (_zoomFit) { _videoTx = _videoTy = 0; }
        else
        {
            if (anchor is { } a)
            {
                // アンカーの下の映像上の点が、拡大縮小後も同じ場所に来るよう平行移動を補正
                double ax = a.X - w / 2, ay = a.Y - h / 2, k = s / _videoScale;
                _videoTx = ax - (ax - _videoTx) * k;
                _videoTy = ay - (ay - _videoTy) * k;
            }
            ClampVideoPan(s);
        }
        _videoScale = s;
        PreviewZoomText.Text = $"{Math.Round(_zoom * 100)}%";
        if (VideoTransform() is { } t)
        {
            // 表示部は枠いっぱい（Stretch=Fill）にして、縦横の倍率は映像の本来の大きさから自分で決める。
            // 表示部任せ（Uniform）だと、webm などで縦横比が崩れて縦長になることがあったため。
            // 反転は負の倍率、回転は Rotation（倍率→回転→移動の順。反転してから回す）
            t.ScaleX = (_flip ? -1 : 1) * _imageW * _zoom / RasterScale / w;
            t.ScaleY = _imageH * _zoom / RasterScale / h;
            t.Rotation = _rot * 90;
            t.TranslateX = _videoTx;
            t.TranslateY = _videoTy;
        }
    }

    private void ClampVideoPan(double s)
    {
        double w = PreviewVideo.ActualWidth, h = PreviewVideo.ActualHeight, fit = FitScale();
        double cw = EffW * fit / RasterScale * s, ch = EffH * fit / RasterScale * s; // 拡大後の映像の大きさ（DIP）
        double mx = Math.Max(0, (cw - w) / 2), my = Math.Max(0, (ch - h) / 2);
        _videoTx = Math.Clamp(_videoTx, -mx, mx);
        _videoTy = Math.Clamp(_videoTy, -my, my);
    }

    // 動画のポインター操作（画像と同じ）: 拡大中のドラッグ＝移動、小さな動きはクリック＝左半分で前／右半分で次、中クリック＝全体。
    // 操作帯（シークバー＋操作パネル）の上では何もしない（VideoControlsTop より下）。
    private bool _videoPressed, _videoDragged;
    private Windows.Foundation.Point _videoPressPoint;
    private double _videoStartTx, _videoStartTy;

    private void InitVideoPointer()
    {
        Activated += (_, e) => { if (e.WindowActivationState == WindowActivationState.Deactivated) VideoPointerLeft(); }; // 別のウィンドウへ移ったらカーソルを戻す
        // 表示／非表示を PreviewVideo に連動（透明な受け口が画像側の操作を邪魔しないように）
        PreviewVideo.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => VideoCursorHost.Visibility = PreviewVideo.Visibility);
        void Add(RoutedEvent ev, Microsoft.UI.Xaml.Input.PointerEventHandler h) => VideoCursorHost.AddHandler(ev, h, true);
        // 動画の枠に入った／出た: 透明にしていたら戻し、位置の記憶を捨てる（出て同じ位置に入り直しても「動いた」と数える）
        Add(UIElement.PointerEnteredEvent, (s, e) => VideoPointerLeft());
        Add(UIElement.PointerExitedEvent, (s, e) => VideoPointerLeft());
        Add(UIElement.PointerPressedEvent, (s, e) =>
        {
            if (!_videoMode) return;
            var pt = e.GetCurrentPoint(PreviewVideo);
            VideoPointerMoved(pt.Position, force: true, window: e.GetCurrentPoint(null).Position); // クリックしたらカーソルを出す
            if (pt.Position.Y >= VideoControlsTop()) return;
            if (pt.Properties.IsMiddleButtonPressed) { FitPreview(); return; }
            if (!pt.Properties.IsLeftButtonPressed) return;
            _videoPressed = VideoCursorHost.CapturePointer(e.Pointer);
            _videoDragged = false;
            _videoPressPoint = pt.Position;
            _videoStartTx = _videoTx; _videoStartTy = _videoTy;
        });
        Add(UIElement.PointerMovedEvent, (s, e) =>
        {
            if (!_videoMode) return;
            var pos = e.GetCurrentPoint(PreviewVideo).Position;
            if (!VideoPointerMoved(pos, window: e.GetCurrentPoint(null).Position)) return; // 位置が同じイベントは無視（カーソルを消している間に出し直さない）
            if (!_videoDragged) UpdateVideoCursor(pos);
            if (!_videoPressed) return;
            double dx = pos.X - _videoPressPoint.X, dy = pos.Y - _videoPressPoint.Y;
            if (!_videoDragged && Math.Abs(dx) + Math.Abs(dy) < 5) return; // 小さな動きはクリック扱い
            _videoDragged = true;
            _cursorKind = "move";
            VideoCursorHost.SetCursor(InputSystemCursor.Create(InputSystemCursorShape.SizeAll));
            if (!_zoomFit) SetVideoPan(_videoStartTx + dx, _videoStartTy + dy);
        });
        Add(UIElement.PointerReleasedEvent, (s, e) =>
        {
            if (!_videoPressed) return;
            _videoPressed = false;
            VideoCursorHost.ReleasePointerCaptures();
            var pos = e.GetCurrentPoint(PreviewVideo).Position;
            if (_videoDragged) { UpdateVideoCursor(pos); return; }
            TogglePlayback();   // クリック＝一時停止のON/OFF
        });
        var cancel = new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => { _videoPressed = false; VideoCursorHost.ReleasePointerCaptures(); });
        Add(UIElement.PointerCanceledEvent, cancel);
        Add(UIElement.PointerCaptureLostEvent, cancel);
    }

    private void SetVideoPan(double tx, double ty)
    {
        _videoTx = tx; _videoTy = ty;
        ClampVideoPan(_videoScale);
        if (VideoTransform() is { } t) { t.TranslateX = _videoTx; t.TranslateY = _videoTy; }
    }

    private void PanVideo(double dx, double dy) => SetVideoPan(_videoTx + dx, _videoTy + dy);

    private double FitScale()
    {
        if (_videoMode)
        {
            double pw = PreviewVideo.ActualWidth * RasterScale, ph = PreviewVideo.ActualHeight * RasterScale;
            if (_imageW <= 0 || _imageH <= 0 || pw <= 0 || ph <= 0) return 1;
            return Math.Min(pw / EffW, ph / EffH); // 動画は小さくても枠いっぱいに出す（従来どおり）
        }
        if (_imageW <= 0 || _imageH <= 0) return 1;
        var vw = PreviewScroll.ActualWidth * RasterScale;
        var vh = PreviewScroll.ActualHeight * RasterScale;
        if (vw <= 0 || vh <= 0) return 1;
        return Math.Min(vw / EffW, vh / EffH); // 小さい画像も、ペインいっぱいまで拡大する（動画と同じ）
    }

    /// <summary>倍率を画像の大きさに反映する。anchor は、拡大縮小しても動かしたくない、ビューポート内の点（DIP）。</summary>
    private void ApplyZoom(Windows.Foundation.Point? anchor = null)
    {
        if (_videoMode) { ApplyVideoZoom(anchor); return; }
        if (_imageW <= 0) return;
        if (_zoomFit) _zoom = FitScale();
        _zoom = Math.Clamp(_zoom, MinZoom, MaxZoom);

        var oldW = PreviewImageBox.ActualWidth;
        var oldH = PreviewImageBox.ActualHeight;
        var oldH0 = PreviewScroll.HorizontalOffset;
        var oldV0 = PreviewScroll.VerticalOffset;

        PreviewImage.Width = _imageW * _zoom / RasterScale;     // 変形前の大きさ
        PreviewImage.Height = _imageH * _zoom / RasterScale;
        PreviewImageBox.Width = EffW * _zoom / RasterScale;     // 回転後の大きさ（スクロールの範囲）
        PreviewImageBox.Height = EffH * _zoom / RasterScale;
        // Canvas の中で、変形前の画像を中央に置く（Grid だと、回転後に枠からはみ出す側が切られた）
        Canvas.SetLeft(PreviewImage, (PreviewImageBox.Width - PreviewImage.Width) / 2);
        Canvas.SetTop(PreviewImage, (PreviewImageBox.Height - PreviewImage.Height) / 2);
        PreviewZoomText.Text = $"{Math.Round(_zoom * 100)}%";

        if (anchor is { } a && oldW > 0 && oldH > 0 && !_zoomFit)
        {
            PreviewScroll.UpdateLayout();
            // アンカーの下にあった画像上の位置（0〜1）が、拡大縮小後も同じ場所に来るようにスクロールする
            var fx = (oldH0 + a.X) / Math.Max(oldW, PreviewScroll.ViewportWidth);
            var fy = (oldV0 + a.Y) / Math.Max(oldH, PreviewScroll.ViewportHeight);
            var newW = Math.Max(PreviewImageBox.Width, PreviewScroll.ViewportWidth);
            var newH = Math.Max(PreviewImageBox.Height, PreviewScroll.ViewportHeight);
            PreviewScroll.ChangeView(fx * newW - a.X, fy * newH - a.Y, null, true);
        }
        else if (_zoomFit)
        {
            PreviewScroll.ChangeView(0, 0, null, true);
        }
    }

    private void ZoomTo(double scale, Windows.Foundation.Point? anchor = null)
    {
        if (_imageW <= 0) return;
        _zoomFit = false;
        _zoom = scale;
        ApplyZoom(anchor);
    }

    internal void ZoomStep(int dir, Windows.Foundation.Point? anchor = null)
        => ZoomTo(_zoom * (dir > 0 ? 1.25 : 1 / 1.25), anchor);

    private Windows.Foundation.Point ViewCenter()
        => _videoMode ? new(PreviewVideo.ActualWidth / 2, PreviewVideo.ActualHeight / 2) : new(PreviewScroll.ViewportWidth / 2, PreviewScroll.ViewportHeight / 2);

    private void FitPreview() { _zoomFit = true; ApplyZoom(); }
    private void PreviewFit_Click(object sender, RoutedEventArgs e) => FitPreview();
    private void PreviewActual_Click(object sender, RoutedEventArgs e) => ZoomTo(1, ViewCenter());
    private void PreviewZoomIn_Click(object sender, RoutedEventArgs e) => ZoomStep(+1, ViewCenter());
    private void PreviewZoomOut_Click(object sender, RoutedEventArgs e) => ZoomStep(-1, ViewCenter());

    /// <summary>
    /// 動画の上のホイール。ホイール＝設定の動き（既定はシーク小。delta が負＝手前に回す＝先、正＝奥＝前。ほかに音量・拡大縮小）、Ctrl+ホイール＝拡大縮小。
    /// 操作帯（シークバー・操作パネル）の上では何もしない。
    /// </summary>
    internal bool HandleVideoWheel(int delta, bool ctrl, Windows.Foundation.Point inRoot)
    {
        if (delta == 0 || !_videoMode) return false;
        var v = Root.TransformToVisual(PreviewVideo).TransformPoint(inRoot);
        if (v.Y > VideoControlsTop()) return false;
        if (ctrl || _videoWheel == VideoWheelZoom) { ZoomStep(delta > 0 ? +1 : -1, v); return true; }
        if (_videoWheel == VideoWheelVolume) return StepVolume(delta > 0 ? +1 : -1);
        return SeekVideo(delta < 0 ? +1 : -1);
    }

    /// <summary>画像の上のホイール（ペイン内では文字の大きさではなく拡大縮小に使う）。</summary>
    internal bool HandlePreviewWheel(UIElement source, int delta, Windows.Foundation.Point inRoot)
    {
        if (delta == 0) return false;
        if (PreviewCursorHost.Visibility != Visibility.Visible) return false;
        var p = Root.TransformToVisual(PreviewScroll).TransformPoint(inRoot);
        ZoomStep(delta > 0 ? +1 : -1, p);
        return true;
    }

    // ---- 画像のドラッグ（拡大中は移動）とクリック（前／次） ----

    private bool _imagePressed, _imageDragged;

    private void InitPreviewPointer()
    {
        // ScrollViewer が処理済みにしても受け取る。スクロールバーの上は除く（各ハンドラーで判定）
        PreviewCursorHost.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(PreviewImage_PointerPressed), true);
        PreviewCursorHost.AddHandler(UIElement.PointerMovedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(PreviewImage_PointerMoved), true);
        PreviewCursorHost.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(PreviewImage_PointerReleased), true);
        PreviewCursorHost.AddHandler(UIElement.PointerCanceledEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(PreviewImage_PointerCanceled), true);
        PreviewCursorHost.AddHandler(UIElement.PointerCaptureLostEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(PreviewImage_PointerCanceled), true);
    }

    private static bool IsOnScrollBar(object? source)
    {
        for (var o = source as DependencyObject; o is not null; o = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(o))
            if (o is Microsoft.UI.Xaml.Controls.Primitives.ScrollBar) return true;
        return false;
    }
    private Windows.Foundation.Point _imagePressPoint, _imageStartOffset;

    private void PreviewImage_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(PreviewScroll);
        if (IsOnScrollBar(e.OriginalSource)) return;
        if (pt.Properties.IsMiddleButtonPressed) { FitPreview(); return; } // 中クリック＝全体表示に戻す
        if (!pt.Properties.IsLeftButtonPressed) return;
        _imagePressed = PreviewCursorHost.CapturePointer(e.Pointer);
        _imageDragged = false;
        _imagePressPoint = pt.Position;
        _imageStartOffset = new(PreviewScroll.HorizontalOffset, PreviewScroll.VerticalOffset);
    }

    private void PreviewImage_PointerMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (IsOnScrollBar(e.OriginalSource)) { PreviewCursorHost.SetCursor(InputSystemCursor.Create(InputSystemCursorShape.Arrow)); _cursorKind = "arrow"; return; }
        if (!_imageDragged) UpdatePreviewCursor(e.GetCurrentPoint(PreviewScroll).Position.X);
        if (!_imagePressed) return;
        var pos = e.GetCurrentPoint(PreviewScroll).Position;
        var dx = pos.X - _imagePressPoint.X;
        var dy = pos.Y - _imagePressPoint.Y;
        if (!_imageDragged && Math.Abs(dx) + Math.Abs(dy) < 5) return; // 小さな動きはクリック扱い
        _imageDragged = true;
        _cursorKind = "move";
        PreviewCursorHost.SetCursor(InputSystemCursor.Create(InputSystemCursorShape.SizeAll)); // 移動中
        PreviewScroll.ChangeView(_imageStartOffset.X - dx, _imageStartOffset.Y - dy, null, true);
    }

    private void PreviewImage_PointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_imagePressed) return;
        _imagePressed = false;
        PreviewCursorHost.ReleasePointerCaptures();
        if (_imageDragged) { UpdatePreviewCursor(e.GetCurrentPoint(PreviewScroll).Position.X); return; }
        // クリック: ペインの左半分＝前、右半分＝次
        var x = e.GetCurrentPoint(PreviewScroll).Position.X;
        NavigatePreview(x < PreviewScroll.ActualWidth / 2 ? -1 : +1, byMouse: true);
    }

    private void PreviewImage_PointerCanceled(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _imagePressed = false;
        PreviewCursorHost.ReleasePointerCaptures();
    }
}
