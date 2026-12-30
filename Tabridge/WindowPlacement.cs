using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace Tabridge;

/// <summary>ウィンドウの位置・サイズ・最大化状態を保存し、次回起動時に復元する。</summary>
public sealed class WindowPlacement
{
    private readonly Window _window;
    private readonly AppSettings _settings;
    private readonly Action _changed;

    // 最大化中は AppWindow の値が最大化サイズになるため、通常状態の位置とサイズを覚えておく
    private RectInt32 _normal;
    private bool _maximized;

    private WindowPlacement(Window window, AppSettings settings, Action changed)
    {
        _window = window;
        _settings = settings;
        _changed = changed;
    }

    /// <summary>保存済みの位置を復元し、以後の変更を追跡する（変更のたびに <paramref name="changed"/> を呼ぶ）。</summary>
    public static WindowPlacement Attach(Window window, AppSettings settings, Action changed)
    {
        var placement = new WindowPlacement(window, settings, changed);
        placement.Restore();
        placement.Track();
        return placement;
    }

    private AppWindow App => _window.AppWindow;

    private void Restore()
    {
        var w = _settings.Window;
        if (w is { X: { } x, Y: { } y, Width: { } width, Height: { } height })
        {
            var rect = new RectInt32(x, y, width, height);
            // モニターを外した等で画面外になっていたら無視する
            if (DisplayArea.GetFromRect(rect, DisplayAreaFallback.None) is not null)
            {
                // 先に移動して保存先のモニターへ載せ、DPI の変化（サイズの再計算）を済ませてから
                // サイズを指定する。MoveAndResize 一括だと、倍率が100%以外のモニターで
                // 起動のたびにサイズが縮んでいく。
                App.Move(new PointInt32(rect.X, rect.Y));
                App.Resize(new SizeInt32(rect.Width, rect.Height));
            }
        }
        if (w.Maximized && App.Presenter is OverlappedPresenter p) p.Maximize();
    }

    private void Track()
    {
        Remember();
        App.Changed += (_, _) =>
        {
            Remember();
            _changed();
        };
    }

    private void Remember()
    {
        var state = (App.Presenter as OverlappedPresenter)?.State;
        _maximized = state == OverlappedPresenterState.Maximized;
        if (state == OverlappedPresenterState.Restored)
            _normal = new RectInt32(App.Position.X, App.Position.Y, App.Size.Width, App.Size.Height);
    }

    /// <summary>現在のウィンドウ状態を設定へ書き込む（ファイルへの保存は呼び出し側）。</summary>
    public void WriteToSettings()
    {
        var w = _settings.Window;
        w.Maximized = _maximized;
        if (_normal.Width > 0 && _normal.Height > 0)
        {
            w.X = _normal.X;
            w.Y = _normal.Y;
            w.Width = _normal.Width;
            w.Height = _normal.Height;
        }
    }
}
