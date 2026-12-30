using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Tabridge;

/// <summary>列ヘッダー右端のつまみ。左右ドラッグで移動量を通知する。</summary>
public sealed partial class ColumnResizer : Grid
{
    private bool _dragging;
    private double _lastX;

    /// <summary>前回からの横方向の移動量（px）。</summary>
    public event Action<double>? Dragged;

    /// <summary>ダブルクリックされた。</summary>
    public event Action? DoubleClicked;

    /// <summary>線を引く側（既定は右端）。</summary>
    public HorizontalAlignment LineAlignment
    {
        get => ((FrameworkElement)Children[0]).HorizontalAlignment;
        set => ((FrameworkElement)Children[0]).HorizontalAlignment = value;
    }

    private bool _isRow;

    /// <summary>上下にドラッグして高さを変える、横向きのつまみにする（線は上端）。</summary>
    public bool IsRowResizer
    {
        get => _isRow;
        set
        {
            _isRow = value;
            if (!value) return;
            Width = double.NaN;
            Height = 10;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Top;
            var line = (FrameworkElement)Children[0];
            line.Width = double.NaN;
            line.Height = 1;
            line.HorizontalAlignment = HorizontalAlignment.Stretch;
            line.VerticalAlignment = VerticalAlignment.Top;
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeNorthSouth);
        }
    }

    public ColumnResizer()
    {
        Width = 10;
        HorizontalAlignment = HorizontalAlignment.Right;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); // 透明でも当たり判定を持たせる
        Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Width = 1,
            HorizontalAlignment = HorizontalAlignment.Right,
            Fill = LineBrush(),
        });
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);

        DoubleTapped += (_, e) => { DoubleClicked?.Invoke(); e.Handled = true; };
        Tapped += (_, e) => e.Handled = true; // つまみのクリックが、下の列ヘッダーの「並べ替え」にならないように
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnEnd;
        PointerCanceled += OnEnd;
        PointerCaptureLost += OnEnd;
    }

    /// <summary>
    /// 境界線の色。テーマの既定色は薄い(白22%)と濃い(白54%)しかないため、中間の約40%を直接指定する。
    /// </summary>
    private static Brush LineBrush()
    {
        var dark = Application.Current.RequestedTheme == ApplicationTheme.Dark;
        byte c = dark ? (byte)0xFF : (byte)0x00;
        return new SolidColorBrush(Windows.UI.Color.FromArgb(0x66, c, c, c));
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        _dragging = CapturePointer(e.Pointer);
        _lastX = Along(e);
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        var x = Along(e);
        var delta = x - _lastX;
        _lastX = x;
        if (delta != 0) Dragged?.Invoke(delta);
        e.Handled = true;
    }

    private double Along(PointerRoutedEventArgs e)
        => _isRow ? e.GetCurrentPoint(null).Position.Y : e.GetCurrentPoint(null).Position.X;

    private void OnEnd(object sender, PointerRoutedEventArgs e)
    {
        _dragging = false;
        ReleasePointerCaptures();
    }
}
