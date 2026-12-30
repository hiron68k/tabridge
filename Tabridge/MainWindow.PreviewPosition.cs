using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Tabridge;

// プレビューペインの位置（右／ファイル一覧の下）。右は幅を MainWindow.Preview.cs の AutoFitPreview が決める。
// 下は、本体の高さに対する割合で高さを決める（境界線のドラッグで変え、ダブルクリックで半分に戻す）。
public sealed partial class MainWindow
{
    private const double DefaultPreviewBottomRatio = 0.5;
    private const double MinPreviewHeight = 260;   // これより低いと、動画の操作バーと操作パネルが収まらない
    private const double MinListHeight = 120;

    private bool _previewBottom;
    private double _previewBottomRatio = DefaultPreviewBottomRatio;

    /// <summary>表示の ON/OFF と位置に合わせて、ペインと境界線を置き直す。</summary>
    private void ApplyPreviewLayout()
    {
        var on = PreviewToggle.IsChecked == true;
        var bottom = _previewBottom;
        PreviewPane.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(PreviewPane, bottom ? 2 : 3);
        Grid.SetRow(PreviewPane, bottom ? 1 : 0);
        Grid.SetRowSpan(PreviewPane, bottom ? 1 : 2);
        PreviewPane.BorderThickness = bottom ? new Thickness(0, 1, 0, 0) : new Thickness(1, 0, 0, 0);
        PreviewSideResizer.Visibility = on && !bottom ? Visibility.Visible : Visibility.Collapsed;
        PreviewBottomResizer.Visibility = on && bottom ? Visibility.Visible : Visibility.Collapsed;
        PreviewColumn.Width = on && !bottom ? new GridLength(_previewWidth) : new GridLength(0);
        PreviewRow.Height = new GridLength(0);
        AutoFitPreview();
        // 右から下（またはその逆）へ移すと、大きさの通知だけでは動画の枠が古いままになる
        if (on && !bottom) PreviewVideo.Width = Math.Max(0, _previewWidth - 16);
        UpdateVideoMaxHeight();
    }

    /// <summary>下に置くときの高さを、本体の大きさに合わせる。</summary>
    private void FitBottomPreview()
    {
        var total = BodyGrid.ActualHeight;
        if (total <= 0) return;
        var max = Math.Max(MinPreviewHeight, total - MinListHeight);
        var height = Math.Round(Math.Clamp(total * _previewBottomRatio, MinPreviewHeight, max));
        PreviewRow.Height = new GridLength(height);
        PreviewVideo.Width = Math.Max(0, PreviewAvailable() - 16);
        UpdateVideoMaxHeight();
    }

    private void PreviewBottomResizer_Dragged(double delta)
    {
        var total = BodyGrid.ActualHeight;
        if (total <= 0) return;
        var max = Math.Max(MinPreviewHeight, total - MinListHeight);
        var height = Math.Clamp(PreviewRow.Height.Value - delta, MinPreviewHeight, max); // 上へドラッグ＝高くなる
        _previewBottomRatio = height / total;
        FitBottomPreview();
        ScheduleSave();
    }

    private void PreviewBottomResizer_DoubleClicked()
    {
        _previewBottomRatio = DefaultPreviewBottomRatio;
        FitBottomPreview();
        ScheduleSave();
    }

    /// <summary>位置の設定を反映する（設定画面・テスト共通）。</summary>
    internal void ApplyPreviewPosition(bool bottom)
    {
        if (_previewBottom == bottom) return;
        _previewBottom = bottom;
        ApplyPreviewLayout();
        ScheduleSave();
    }

    /// <summary>ペインが下に出ると一覧が低くなるので、選んでいる項目が隠れないようにする。</summary>
    private void KeepSelectionVisible()
    {
        if (!_previewBottom || FileList.SelectedItem is not { } item) return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!_windowClosed && FileList.SelectedItem == item) FileList.ScrollIntoView(item);
        });
    }
}
