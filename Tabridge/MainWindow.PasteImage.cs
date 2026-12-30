using System.Runtime.InteropServices.WindowsRuntime;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Tabridge;

// クリップボードの画像（スクリーンショットや、ブラウザで「画像をコピー」したもの）を、
// 「名前を付けて保存」で今のフォルダーへ保存する。Ctrl+V・右クリックの「貼り付け」は、
// クリップボードにファイルがなく画像があるときにここへ来る。
public sealed partial class MainWindow
{
    internal const uint PasteImageCommandId = 0x8001; // ShellMenu の IdLast（0x7FFF）より大きい
    private const string PasteImageLabel = "画像を名前を付けて保存…";
    private bool _imagePasteBusy;

    /// <summary>保存先にするフォルダー（空き領域のメニュー＝今のフォルダー、フォルダー1つ＝その中）。出さないときは null。</summary>
    private static string? PasteImageTarget(List<string> paths, string folder)
    {
        var target = paths.Count == 0 ? folder : paths.Count == 1 ? paths[0] : null;
        return target is not null && Directory.Exists(target) && ClipboardFiles.HasImageOnly() ? target : null;
    }

    /// <summary>クリップボードの画像を folder に保存する。dest が null ならダイアログで名前を決める（テストモードは直接渡す）。</summary>
    internal async Task<bool> PasteImageAsync(string folder, string? dest = null)
    {
        if (_imagePasteBusy) return false;
        _imagePasteBusy = true;
        try
        {
            // ダイアログを出している間にクリップボードが変わってもよいように、先に読み込む
            var source = await ReadClipboardImageAsync();
            if (source is null)
            {
                StatusText.Text = "クリップボードに画像がありません";
                return false;
            }

            if (dest is null)
            {
                var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(AppWindow.Id)
                {
                    SuggestedFolder = folder,
                    SuggestedFileName = $"画像 {DateTime.Now:yyyy-MM-dd HHmmss}",
                };
                picker.FileTypeChoices.Add("JPEG 画像", [".jpg", ".jpeg"]);
                picker.FileTypeChoices.Add("PNG 画像", [".png"]);
                picker.FileTypeChoices.Add("ビットマップ", [".bmp"]);
                picker.DefaultFileExtension = ".jpg"; // 最初に選ぶ形式（並び順だけでは決まらない）
                var result = await picker.PickSaveFileAsync();
                if (result is null) return false;
                dest = result.Path;
            }

            var existed = File.Exists(dest);
            var data = await EncodeImageAsync(source, Path.GetExtension(dest));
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

            // 上書きした場合は、前の中身を戻せないので履歴に積まない
            if (!existed) RecordUndo(new SaveImageAction(dest, data));
            await RefreshAsync(keepView: true);
            SelectPaths([dest]);
            StatusText.Text = $"「{Path.GetFileName(dest)}」に保存しました";
            return true;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"画像を保存できませんでした: {ex.Message}";
            return false;
        }
        finally
        {
            _imagePasteBusy = false;
        }
    }

    /// <summary>クリップボードの画像のデータ。透過を保てる「PNG」形式があれば優先し、なければ標準のビットマップ。</summary>
    private static async Task<byte[]?> ReadClipboardImageAsync()
    {
        var view = Clipboard.GetContent();
        IRandomAccessStream? stream = null;
        if (view.Contains("PNG")) stream = await view.GetDataAsync("PNG") as IRandomAccessStream;
        if (stream is null && view.Contains(StandardDataFormats.Bitmap))
            stream = await (await view.GetBitmapAsync()).OpenReadAsync();
        if (stream is null) return null;

        using (stream)
        {
            var copy = new MemoryStream();
            await stream.AsStreamForRead().CopyToAsync(copy);
            return copy.ToArray();
        }
    }

    /// <summary>拡張子に合わせた形式（.jpg/.jpeg、.bmp、それ以外は PNG）に変換する。透過を持てない形式では白を背景にする。</summary>
    private static async Task<byte[]> EncodeImageAsync(byte[] source, string extension, bool flip = false, int rot = 0, int width = 0, int height = 0)
    {
        var (encoderId, opaque) = extension.ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => (BitmapEncoder.JpegEncoderId, true),
            ".bmp" => (BitmapEncoder.BmpEncoderId, true),
            _ => (BitmapEncoder.PngEncoderId, false),
        };

        using var input = new MemoryStream(source).AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(input);
        // 指定があればその大きさに引き伸ばす（縦横比が画素と違う動画のフレーム）。回転は引き伸ばした後
        var w = width > 0 ? (uint)width : decoder.PixelWidth;
        var h = height > 0 ? (uint)height : decoder.PixelHeight;
        var provider = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
            new BitmapTransform
            {
                ScaledWidth = w,
                ScaledHeight = h,
                InterpolationMode = BitmapInterpolationMode.Fant,
                Flip = flip ? BitmapFlip.Horizontal : BitmapFlip.None,
                Rotation = rot switch { 1 => BitmapRotation.Clockwise90Degrees, 2 => BitmapRotation.Clockwise180Degrees, 3 => BitmapRotation.Clockwise270Degrees, _ => BitmapRotation.None },
            }, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        var pixels = provider.DetachPixelData();
        if (opaque)
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var a = pixels[i + 3];
                if (a == 255) continue;
                for (var c = 0; c < 3; c++) pixels[i + c] = (byte)((pixels[i + c] * a + 255 * (255 - a)) / 255);
                pixels[i + 3] = 255;
            }

        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(encoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, opaque ? BitmapAlphaMode.Ignore : BitmapAlphaMode.Straight,
            (rot & 1) == 1 ? h : w, (rot & 1) == 1 ? w : h,
            decoder.DpiX, decoder.DpiY, pixels);
        await encoder.FlushAsync();

        output.Seek(0);
        var result = new MemoryStream();
        await output.AsStreamForRead().CopyToAsync(result);
        return result.ToArray();
    }
}
