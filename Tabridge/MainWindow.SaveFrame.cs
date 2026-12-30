using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Windows.Media.Editing;
using Windows.Media.Playback;
using Windows.Storage;

namespace Tabridge;

// プレビュー中の動画の、今のフレームを静止画で保存する。
// 表示中の回転・反転は反映する。拡大・移動は反映せず、フレーム全体を映像の表示サイズで保存する。
public sealed partial class MainWindow
{
    private bool _frameSaveBusy;
    private int _frameW, _frameH;   // 動画の画素数（表示サイズへの引き伸ばし前）

    private void PreviewSaveFrame_Click(object sender, RoutedEventArgs e) => Track(SaveFrameAsync());

    internal string TestStatusText => StatusText.Text;

    /// <summary>今のフレームを保存する。dest が null ならダイアログで名前を決める（テストモードは直接渡す）。成功したら保存先。</summary>
    internal async Task<string?> SaveFrameAsync(string? dest = null)
    {
        if (_frameSaveBusy) return null;
        if (!_videoMode || _videoPath is not { } video || PreviewVideo.MediaPlayer is not { } player || _imageW <= 0 || _imageH <= 0)
        {
            StatusText.Text = "動画を表示しているときだけ保存できます";
            return null;
        }
        _frameSaveBusy = true;
        // 押した時点のフレームを保存する。見えている絵が変わらないよう、ダイアログを閉じるまで一時停止する
        var session = player.PlaybackSession;
        var wasPlaying = session.PlaybackState == MediaPlaybackState.Playing;
        player.Pause();
        UpdatePlayGlyph();
        var position = session.Position;
        var (width, height, flip, rot) = ((int)Math.Round(_imageW), (int)Math.Round(_imageH), _flip, _rot);
        var (frameW, frameH) = _frameW > 0 && _frameH > 0 ? (_frameW, _frameH) : (width, height);
        try
        {
            if (dest is null)
            {
                var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(AppWindow.Id)
                {
                    SuggestedFolder = Path.GetDirectoryName(video),
                    SuggestedFileName = $"{Path.GetFileNameWithoutExtension(video)} {position:hh\\.mm\\.ss\\.fff}",
                };
                picker.FileTypeChoices.Add("JPEG 画像", [".jpg", ".jpeg"]);
                picker.FileTypeChoices.Add("PNG 画像", [".png"]);
                picker.FileTypeChoices.Add("ビットマップ", [".bmp"]);
                picker.DefaultFileExtension = ".jpg";
                var result = await picker.PickSaveFileAsync();
                if (result is null) return null;
                dest = result.Path;
            }

            StatusText.Text = "フレームを保存しています…";
            var frame = await ReadFrameAsync(video, position, frameW, frameH);
            var data = await EncodeImageAsync(frame, Path.GetExtension(dest), flip, rot, width, height);
            var existed = File.Exists(dest);
            var tmp = dest + ".fdtmp";
            try
            {
                await File.WriteAllBytesAsync(tmp, data);
                File.Move(tmp, dest, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }

            // 選択は動かさない（保存した画像を選ぶと、動画のプレビューが切り替わってしまう）
            if (!existed) RecordUndo(new SaveImageAction(dest, data));
            RefreshKeepingView(onlyIfChanged: true);
            StatusText.Text = $"「{Path.GetFileName(dest)}」に保存しました";
            return dest;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"フレームを保存できませんでした: {ex.Message}";
            return null;
        }
        finally
        {
            _frameSaveBusy = false;
            if (wasPlaying && ReferenceEquals(PreviewVideo.MediaPlayer, player)) { player.Play(); UpdatePlayGlyph(); }
        }
    }

    /// <summary>動画の position のフレームを、指定の大きさの画像データ（Windows が返す JPEG）として読み出す。
    /// 大きさには画素数を渡すこと。縦横比の違う大きさを頼むと、引き伸ばさずに黒帯が付く。</summary>
    private static async Task<byte[]> ReadFrameAsync(string video, TimeSpan position, int width, int height)
    {
        var file = await StorageFile.GetFileFromPathAsync(video);
        var composition = new MediaComposition();
        composition.Clips.Add(await MediaClip.CreateFromFileAsync(file));
        using var image = await composition.GetThumbnailAsync(position, width, height, VideoFramePrecision.NearestFrame);
        var copy = new MemoryStream();
        await image.AsStreamForRead().CopyToAsync(copy);
        return copy.ToArray();
    }
}
