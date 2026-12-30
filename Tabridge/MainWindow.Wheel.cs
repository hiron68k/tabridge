using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace Tabridge;

// アプリ全体のマウスホイール。画像の上＝拡大縮小、動画の上＝10秒ジャンプ／Ctrl+ホイールで拡大縮小（回している間はマウスを動かした扱い）、
// それ以外は Ctrl+ホイールで文字の大きさ。
public sealed partial class MainWindow
{
    private void InitWheel()
    {
        // 一覧やツリーがホイールを処理済みでも受け取る
        Root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(Root_PointerWheelChanged), true);
    }

    private void Root_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(Root).Properties.MouseWheelDelta;
        // プレビューの画像の上では、ホイールは画像の拡大縮小（Ctrl の有無によらず）
        if (e.OriginalSource is DependencyObject src && IsInside(src, PreviewCursorHost))
        {
            if (HandlePreviewWheel(PreviewCursorHost, delta, e.GetCurrentPoint(Root).Position)) e.Handled = true;
            return;
        }
        // 動画の上: ホイール＝10秒ジャンプ（手前に回す＝進む、奥＝戻る）、Ctrl+ホイール＝拡大縮小
        // ホイールを回している間は、マウスを動かしているのと同じ扱い（操作パネルを出し、消していたカーソルも戻す）
        if (_videoMode && e.OriginalSource is DependencyObject wsrc && IsInside(wsrc, VideoCursorHost))
        {
            PreviewPointerActivity(forced: true);
            VideoPointerMoved(e.GetCurrentPoint(VideoCursorHost).Position, force: true, window: e.GetCurrentPoint(null).Position);
        }
        if (_videoMode && e.OriginalSource is DependencyObject vsrc && IsInside(vsrc, VideoCursorHost)
            && HandleVideoWheel(delta, e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control), e.GetCurrentPoint(Root).Position))
        {
            e.Handled = true;
            return;
        }
        if (!e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control)) return;
        if (delta != 0) ChangeFontLevel(delta > 0 ? +1 : -1);
        e.Handled = true;
    }

    private static bool IsInside(DependencyObject node, DependencyObject container)
    {
        for (var o = node; o is not null; o = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(o))
            if (o == container) return true;
        return false;
    }
}
