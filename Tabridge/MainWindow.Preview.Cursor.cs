using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Tabridge;

// プレビュー: カーソル（動画再生中の自動非表示、画像の前／次の＜＞）。
public sealed partial class MainWindow
{
    // ---- 再生中、マウスが1秒止まったらカーソルを消す ----
    // 動画の枠の中でマウスが1秒動かず、再生中で、操作パネルの上でもドラッグ中でもなければ、カーソルを透明にする（Cursors.dll のリソース 103）。
    // マウスを動かす・クリックする・一時停止する・枠から出る・動画を閉じると元に戻す。位置が同じ PointerMoved は「動いた」に数えない。

    private readonly Microsoft.UI.Xaml.DispatcherTimer _cursorHideTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _videoCursorHidden, _videoCursorTimerHooked;
    private Windows.Foundation.Point? _videoLastPointer, _videoLastWindow;
    private InputCursor? _blankCursor;

    /// <summary>
    /// 動画の上でマウスが動いた。pos は動画の中の座標、window はウィンドウ上の座標（実マウスのとき）。
    /// 前回に「動いた」と数えた位置から3px未満（マウスのセンサーのぶれを無視）なら false（何もしない）。比べるのはウィンドウ上の座標: 操作バーが消えるなどで画面が
    /// 再配置されると、マウスが止まっていても PointerMoved が来て、動画の中の座標が変わることがあるため。
    /// </summary>
    private bool VideoPointerMoved(Windows.Foundation.Point pos, bool force = false, Windows.Foundation.Point? window = null)
    {
        if (!_videoCursorTimerHooked) { _videoCursorTimerHooked = true; _cursorHideTimer.Tick += (_, _) => { _cursorHideTimer.Stop(); HideVideoCursorIfIdle(); }; }
        var key = window ?? pos;
        if (!force && _videoLastWindow is { } last && Math.Abs(last.X - key.X) < 3 && Math.Abs(last.Y - key.Y) < 3) return false;
        _videoLastWindow = key;
        _videoLastPointer = pos;
        if (_videoCursorHidden) ShowVideoCursor();
        _cursorHideTimer.Stop();
        _cursorHideTimer.Start();
        return true;
    }


    private void HideVideoCursorIfIdle()
    {
        if (!_videoMode) return;
        if (_videoPressed) return;
        if (_overBar) return;
        if (_videoLastPointer is not { } p) return;
        if (PreviewVideo.MediaPlayer?.PlaybackSession.PlaybackState != Windows.Media.Playback.MediaPlaybackState.Playing) return;
        if (p.Y >= VideoControlsTop()) return; // 操作バー・パネルの上では消さない
        // マウスの直下の要素を「盾」に固定して、盾にだけ透明カーソルを設定する。
        // 動画の枠（VideoCursorHost）に透明カーソルを設定するだけだと、操作バーが消えて下の要素が入れ替わったあと、WinUI が
        // 数百ミリ秒で矢印に上書きして戻した（実機で確認）。Win32 の SetCursor / ShowCursor は、入力を別スレッドで処理しているため表示に届かない。
        _blankCursor ??= LoadCursor(103);
        if (_blankCursor is null) return;
        VideoCursorShield.Visibility = Visibility.Visible;
        VideoCursorShield.UpdateLayout();               // 当たり判定を確定させてから、カーソルを設定する（先だと、次のポインターの通知まで反映されない）
        VideoCursorShield.SetCursor(_blankCursor);
        _videoCursorHidden = true;
        _cursorKind = "hidden";
    }

    private void ShowVideoCursor()
    {
        VideoCursorShield.Visibility = Visibility.Collapsed;
        _videoCursorHidden = false;
        _cursorKind = "arrow";
        VideoCursorHost.SetCursor(InputSystemCursor.Create(InputSystemCursorShape.Arrow));
    }

    /// <summary>枠の外へ出た・動画を閉じた: 消していれば戻し、待ちをやめる。</summary>
    private void VideoPointerLeft()
    {
        _cursorHideTimer.Stop();
        _videoLastPointer = _videoLastWindow = null;
        if (_videoCursorHidden) ShowVideoCursor();
    }

    private void ResetVideoCursor() => VideoPointerLeft();

    // 動画の操作バーのあたりは、ペインのどこでも「動いた」に数える（パネルの上でも止まれば表示のまま）

    // 動画のクリックは一時停止のON/OFF。前／次の＜＞カーソルは使わない（画像だけ）
    private void UpdateVideoCursor(Windows.Foundation.Point pos)
    {
        _videoCursorHidden = false;
        _cursorKind = "arrow";
        VideoCursorHost.SetCursor(InputSystemCursor.Create(InputSystemCursorShape.Arrow));
    }

    // ---- カーソル（クリックで前／次へ動く向きを形で示す） ----
    // 画像の左半分＝「＜」、右半分＝「＞」。動かせる先が無いときは普通の矢印。Assets/Cursors.dll（tools/make_cursors.py）のリソース 101=＞ 102=＜。

    private const string CursorDll = "Assets\\Cursors.dll";
    private InputCursor? _nextCursor, _prevCursor;
    private string _cursorKind = "arrow"; // arrow | prev | next | move（テスト確認用）

    private static bool _cursorModuleLoaded;

    private InputCursor? LoadCursor(uint id)
    {
        try
        {
            // CreateFromModule は、すでに読み込まれているモジュールを名前で探す。先に読み込んでおかないと見つからず、
            // システムのカーソル（砂時計やI字）に化ける。
            if (!_cursorModuleLoaded)
            {
                System.Runtime.InteropServices.NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, CursorDll));
                _cursorModuleLoaded = true;
            }
            return InputDesktopResourceCursor.CreateFromModule(Path.GetFileName(CursorDll), id);
        }
        catch (Exception) { return null; } // 読めなければ普通の矢印のまま
    }

    private void UpdatePreviewCursor(double xInViewer) => ApplyNavCursor(PreviewCursorHost, xInViewer, PreviewScroll.ActualWidth);

    /// <summary>左半分＝「＜」、右半分＝「＞」。動かせる先が無ければ普通の矢印。</summary>
    private void ApplyNavCursor(CursorGrid host, double x, double width)
    {
        var next = x >= width / 2;
        var canMove = AdjacentMedia(next ? +1 : -1) is not null;
        InputCursor? cursor = null;
        if (canMove)
        {
            cursor = next ? (_nextCursor ??= LoadCursor(101)) : (_prevCursor ??= LoadCursor(102));
            _cursorKind = cursor is null ? "arrow" : next ? "next" : "prev";
        }
        else _cursorKind = "arrow";
        host.SetCursor(cursor ?? InputSystemCursor.Create(InputSystemCursorShape.Arrow));
    }
}
