using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace Tabridge;

public sealed partial class MainWindow
{
    // ウィンドウを掴める領域は、タブの左の余白（TitleDragLeft）と右の空き（TitleDragRegion）の2か所。
    // SetTitleBar は1要素しか指定できないので、キャプション領域を直接設定する。
    private void InitCaptionRegions()
    {
        TitleDragLeft.SizeChanged += (_, _) => UpdateCaptionRegions();
        TitleDragRegion.SizeChanged += (_, _) => UpdateCaptionRegions();
        TitleDragLeft.LayoutUpdated += (_, _) => UpdateCaptionRegions();
    }

    private RectInt32[]? _captionRects;

    /// <summary>ウィンドウが閉じられたか。閉じたあとに <c>Content</c> を読むと例外になり、終了のたびにクラッシュしていた（LayoutUpdated が閉じた後にも来る）。</summary>
    private bool _windowClosed;

    private void UpdateCaptionRegions()
    {
        if (_windowClosed || Content?.XamlRoot is null) return;
        var scale = Content.XamlRoot.RasterizationScale;
        var list = new List<RectInt32>();
        foreach (var el in new FrameworkElement[] { TitleDragLeft, TitleDragRegion })
        {
            if (el.ActualWidth < 1 || el.ActualHeight < 1) continue;
            var p = el.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
            list.Add(new RectInt32((int)Math.Round(p.X * scale), (int)Math.Round(p.Y * scale),
                (int)Math.Round(el.ActualWidth * scale), (int)Math.Round(el.ActualHeight * scale)));
        }
        var arr = list.ToArray();
        if (_captionRects is not null && _captionRects.SequenceEqual(arr)) return;
        _captionRects = arr;
        InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(NonClientRegionKind.Caption, arr);
    }
}
