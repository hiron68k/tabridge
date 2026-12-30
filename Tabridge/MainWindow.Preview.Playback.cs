using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Tabridge;

// プレビュー（動画）: シーク、再生／一時停止。
public sealed partial class MainWindow
{
    // 10秒戻る／進む（<< >> ボタンと PageUp / PageDown）。コマ送り／逆コマ送りは「.」「,」とパネルのボタン。
    // 将来は秒数・キーを設定画面で変えられるようにする。
    // シーク幅は小・中・大の3種類（既定 10／30／60秒。設定画面で変更。ホイールは小）。
    private readonly int[] _seekSecs = [10, 30, 60];

    internal bool SeekVideo(int dir, int level = 0)
    {
        if (!_videoMode || PreviewVideo.MediaPlayer is not { } player) return false;
        var session = player.PlaybackSession;
        var target = session.Position + TimeSpan.FromSeconds(dir * _seekSecs[level]);
        if (target < TimeSpan.Zero) target = TimeSpan.Zero;
        if (session.NaturalDuration > TimeSpan.Zero && target > session.NaturalDuration) target = session.NaturalDuration;
        session.Position = target;
        UpdateTimeLabels();
        return true;
    }

    /// <summary>1コマ進む（dir=+1）／戻る（dir=-1）。再生中なら一時停止してから動かす。</summary>
    internal bool StepFrame(int dir)
    {
        if (!_videoMode || PreviewVideo.MediaPlayer is not { } player) return false;
        try
        {
            player.Pause();
            if (dir > 0) player.StepForwardOneFrame(); else player.StepBackwardOneFrame();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or NotSupportedException)
        {
            StatusText.Text = "この動画ではコマ送りできません";
            return true;
        }
        UpdatePlayGlyph();
        UpdateTimeLabels();
        return true;
    }

    private void PreviewFrameBack_Click(object sender, RoutedEventArgs e) => StepFrame(-1);
    private void PreviewFrameForward_Click(object sender, RoutedEventArgs e) => StepFrame(+1);

    private void PreviewSeekBack_Click(object sender, RoutedEventArgs e) => SeekVideo(-1);
    private void PreviewSeekForward_Click(object sender, RoutedEventArgs e) => SeekVideo(+1);
    private void PreviewSeekBackMid_Click(object sender, RoutedEventArgs e) => SeekVideo(-1, 1);
    private void PreviewSeekForwardMid_Click(object sender, RoutedEventArgs e) => SeekVideo(+1, 1);
    private void PreviewSeekBackLarge_Click(object sender, RoutedEventArgs e) => SeekVideo(-1, 2);
    private void PreviewSeekForwardLarge_Click(object sender, RoutedEventArgs e) => SeekVideo(+1, 2);

    private void PreviewPlay_Click(object sender, RoutedEventArgs e) => TogglePlayback();

    /// <summary>再生中は一時停止（E769）、止まっているときは再生（E768）のアイコンを出す。</summary>
    private void UpdatePlayGlyph()
    {
        var playing = PreviewVideo.MediaPlayer?.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing;
        PreviewPlayButton.Content = playing ? "\uE769" : "\uE768";
        if (!playing && _videoCursorHidden) ShowVideoCursor(); // 一時停止したらカーソルを戻す
    }

    private void TogglePlayback()
    {
        if (PreviewVideo.MediaPlayer is not { } player) return;
        if (player.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing) player.Pause();
        else player.Play();
        UpdatePlayGlyph();
    }
}
