using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace Tabridge;

// プレビューの回転・反転（画像・動画とも表示のみ）と、画像の回転結果の保存（名前を付けて保存／上書き）。
// 状態は (_flip, _rot)＝「左右反転してから、時計回りに _rot×90 度」。別のファイルに切り替わるとリセットする（保存しない）。
// 画像は Image の RenderTransform、動画は映像の表示部の CompositeTransform（ApplyVideoZoom）で変形し、
// 回転後の大きさ（EffW/EffH）でペインへの収まり・パンの範囲を決める。
public sealed partial class MainWindow
{
    private bool _flip;
    private int _rot;   // 0〜3（時計回りに90度ずつ）

    private bool RotOdd => (_rot & 1) == 1;
    /// <summary>回転後の幅・高さ（ピクセル）。</summary>
    private double EffW => RotOdd ? _imageH : _imageW;
    private double EffH => RotOdd ? _imageW : _imageH;

    private bool IsRotated => _flip || _rot != 0;

    private void RotateMenu_Opening(object? sender, object e)
    {
        var can = CanSaveRotated();
        RotateSaveAsItem.IsEnabled = can;
        RotateOverwriteItem.IsEnabled = can;
    }

    private void RotateItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: string op }) return;
        switch (op)
        {
            case "saveas": Track(SaveRotatedAsync(askOverwrite: false)); return;
            case "overwrite": Track(SaveRotatedAsync(askOverwrite: true)); return;
            default: RotateOp(op); return;
        }
    }

    /// <summary>cw / ccw / 180 / flipH / flipV / reset。今の状態の「あと」に重ねる。</summary>
    internal void RotateOp(string op)
    {
        switch (op)
        {
            case "cw": _rot = (_rot + 1) & 3; break;
            case "ccw": _rot = (_rot + 3) & 3; break;
            case "180": _rot = (_rot + 2) & 3; break;
            case "flipH": _flip = !_flip; _rot = (4 - _rot) & 3; break;                       // 反転は回転の向きを逆にする
            case "flipV": _flip = !_flip; _rot = (4 - _rot + 2) & 3; break;                   // 上下反転＝左右反転＋180度
            case "reset": _flip = false; _rot = 0; break;
            default: return;
        }
        ApplyRotation();
    }

    private void ApplyRotation()
    {
        PreviewImageTransform.ScaleX = _flip ? -1 : 1;
        PreviewImageTransform.Rotation = _rot * 90;
        _zoomFit = true;   // 向きが変わると収まり方が変わるので、全体表示に戻す
        ApplyZoom();
    }

    private void ResetRotation()
    {
        _flip = false; _rot = 0;
        PreviewImageTransform.ScaleX = 1;
        PreviewImageTransform.Rotation = 0;
    }

    // ---- 画像の保存 ----

    private bool CanSaveRotated()
        => IsRotated && !_videoMode && _previewPath is { } p && ImageExtensions.Contains(Path.GetExtension(p));

    /// <summary>回転・反転した画像を保存する。dest が null なら、ダイアログで決める（askOverwrite＝元のファイルへ上書き。確認あり）。
    /// テストモードは dest（またはその上書き）を直接渡す。成功したら保存先、できなければ null。</summary>
    internal async Task<string?> SaveRotatedAsync(bool askOverwrite, string? dest = null)
    {
        if (!CanSaveRotated() || _previewPath is not { } src) { StatusText.Text = "回転・反転した画像を表示しているときだけ保存できます"; return null; }
        var overwrite = dest is null ? askOverwrite : string.Equals(dest, src, StringComparison.OrdinalIgnoreCase);
        if (dest is null)
        {
            if (askOverwrite)
            {
                if (_confirmDialog is not null || _settingsDialog is not null) return null;
                var ext = Path.GetExtension(src).ToLowerInvariant();
                var lossy = ext is ".jpg" or ".jpeg" or ".jfif" or ".webp" or ".heic" or ".avif" ? "\nJPEG などの形式は、保存のときに再圧縮されます。" : "";
                _confirmDialog = new ContentDialog
                {
                    Title = "上書き保存しますか？",
                    Content = new TextBlock { Text = $"「{Path.GetFileName(src)}」を、回転・反転した状態で上書きします。元の画像には戻せません。{lossy}", TextWrapping = TextWrapping.Wrap },
                    PrimaryButtonText = "上書き",
                    CloseButtonText = "キャンセル",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = Content.XamlRoot,
                };
                bool ok;
                try { ok = await _confirmDialog.ShowAsync() == ContentDialogResult.Primary; }
                finally { _confirmDialog = null; }
                if (!ok) return null;
                dest = src;
            }
            else
            {
                var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(AppWindow.Id)
                {
                    SuggestedFolder = Path.GetDirectoryName(src),
                    SuggestedFileName = Path.GetFileNameWithoutExtension(src) + " - 回転",
                };
                picker.FileTypeChoices.Add("画像", [Path.GetExtension(src)]);
                var result = await picker.PickSaveFileAsync();
                if (result is null) return null;
                dest = result.Path;
            }
        }

        try
        {
            await EncodeTransformedAsync(src, dest, _flip, _rot);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"保存できませんでした: {ex.Message}";
            return null;
        }
        StatusText.Text = overwrite ? $"「{Path.GetFileName(dest)}」を上書き保存しました" : $"「{Path.GetFileName(dest)}」に保存しました";
        if (overwrite) { _previewPath = null; UpdatePreview(); }   // 保存した画像を読み直す（向きはリセット）
        RefreshKeepingView(onlyIfChanged: true);
        return dest;
    }

    /// <summary>src を読み、左右反転（flip）してから時計回りに rot×90 度回した画像を dest へ書く（元と同じ形式。一時ファイル経由）。</summary>
    internal static async Task EncodeTransformedAsync(string src, string dest, bool flip, int rot)
    {
        var tmp = dest + ".fdtmp";
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(src);
            using (var input = await file.OpenReadAsync())
            {
                var decoder = await BitmapDecoder.CreateAsync(input);
                using var fs = new FileStream(tmp, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
                using var output = System.IO.WindowsRuntimeStreamExtensions.AsRandomAccessStream(fs);
                var encoder = await BitmapEncoder.CreateForTranscodingAsync(output, decoder);
                encoder.BitmapTransform.Flip = flip ? BitmapFlip.Horizontal : BitmapFlip.None;
                encoder.BitmapTransform.Rotation = rot switch { 1 => BitmapRotation.Clockwise90Degrees, 2 => BitmapRotation.Clockwise180Degrees, 3 => BitmapRotation.Clockwise270Degrees, _ => BitmapRotation.None };
                await encoder.FlushAsync();
            }
            File.Move(tmp, dest, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    // ---- テストモード用 ----

    internal object TestRotate(string op) { RotateOp(op); return new { flip = _flip, rot = _rot }; }
}
