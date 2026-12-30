using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Tabridge;

// 動画のリピート（操作パネルのボタン）。ON のときは動画全体を繰り返し再生する（MediaPlayer.IsLoopingEnabled）。
// 状態はアプリ全体で1つ（次の動画にも引き継ぐ）で、設定にも保存する。
// 将来: 再生が終わったら自動で次のファイルを再生する機能（初版では入れない）。リピートOFFのときだけ働く想定。
public sealed partial class MainWindow
{
    private bool _videoRepeat;

    private void InitRepeat()
    {
        _videoRepeat = _settings.VideoRepeat;
        UpdateRepeatButton();
    }

    private void PreviewRepeat_Click(object sender, RoutedEventArgs e) => SetRepeat(!_videoRepeat);

    private void SetRepeat(bool on)
    {
        _videoRepeat = on;
        if (PreviewVideo.MediaPlayer is { } p) p.IsLoopingEnabled = on;
        UpdateRepeatButton();
        ScheduleSave();
        StatusText.Text = on ? "リピート: ON（動画全体を繰り返す）" : "リピート: OFF";
    }

    /// <summary>ONのときはアクセント色の背景、OFFのときは他のボタンと同じ。</summary>
    private void UpdateRepeatButton()
    {
        if (_videoRepeat) PreviewRepeatButton.Background = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        else PreviewRepeatButton.ClearValue(Microsoft.UI.Xaml.Controls.Control.BackgroundProperty);
        Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(PreviewRepeatButton, _videoRepeat ? "リピート: ON（クリックでOFF）" : "リピート: OFF（クリックでON）");
    }
}
