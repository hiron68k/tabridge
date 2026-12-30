using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Tabridge;

// プレビュー（動画）: 操作バー（テンプレートの差し替え）、シークバーの時刻、音量。
public sealed partial class MainWindow
{
    // ---- 動画の操作バー ----
    // スピーカーのボタン（テンプレートの VolumeMuteButton）は、標準ではクリックで音量調整が開く。
    // ここでは、クリック＝ミュートのON/OFF、マウスが1秒乗ったら音量調整を自動で開く、に差し替える。

    private Microsoft.UI.Xaml.Controls.Primitives.ButtonBase? _volumeButton;

    private void TransportControls_Loaded(object sender, RoutedEventArgs e) { SetupTransport(); PlacePreviewBar(); }

    private FrameworkElement? _controlPanel;   // 動画の操作バーの本体（テンプレートの ControlPanelGrid）

    private FrameworkElement? ControlPanel()
    {
        if (_controlPanel is not null) return _controlPanel;
        var stack = new Stack<DependencyObject>();
        stack.Push(PreviewVideo.TransportControls);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            var n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < n; i++)
            {
                var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i);
                if (child is FrameworkElement { Name: "ControlPanelGrid" } fe)
                {
                    fe.SizeChanged += (_, _) => PlacePreviewBar();
                    return _controlPanel = fe;
                }
                stack.Push(child);
            }
        }
        return null;
    }

    /// <summary>
    /// 操作パネルの位置。画像は下に浮かせる。動画は下の操作バーの真上にぴったり付けて、1つのパネルに見せる
    /// （幅・左端を操作バーに合わせ、境目の角を直角にし、背景も同じにする）。
    /// </summary>
    private void PlacePreviewBar()
    {
        var host = PreviewBar.Parent as FrameworkElement;
        if (PreviewVideo.Visibility == Visibility.Visible && host is not null && ControlPanel() is { ActualWidth: > 0 } panel)
        {
            // シークバー（操作バー）を上、操作パネルをその下に付ける。操作バーはテンプレートが下端に置くので、
            // コントロールの下の余白を操作パネルの高さぶん空けて持ち上げる（テンプレート側の余白 gap は差し引く）。
            var ctl = PreviewVideo.TransportControls;
            var r = panel.TransformToVisual(PreviewVideo).TransformBounds(new Windows.Foundation.Rect(0, 0, panel.ActualWidth, panel.ActualHeight));
            var current = ctl.Margin.Bottom;
            var gap = PreviewVideo.ActualHeight - r.Bottom - current;
            const double below = 8; // パネルの下の余白
            var want = Math.Max(0, PreviewBar.ActualHeight + below - gap);
            if (Math.Abs(want - current) > 0.5) ctl.Margin = new Thickness(0, 0, 0, want);
            PreviewBar.HorizontalAlignment = HorizontalAlignment.Left;
            PreviewBar.VerticalAlignment = VerticalAlignment.Bottom;
            PreviewBar.Width = r.Width;
            PreviewBar.Margin = new Thickness(r.Left, 0, 0, below);
            PreviewBar.CornerRadius = new CornerRadius(0, 0, 8, 8);
            if (panel is Microsoft.UI.Xaml.Controls.Grid g)
            {
                g.CornerRadius = new CornerRadius(8, 8, 0, 0);
                // 背景は画像のパネルと同じ、透過率50%の黒（操作バー側もテンプレートの背景を差し替える）
                g.Background = PreviewBarBackground;
                PreviewBar.Background = PreviewBarBackground;
            }
            return;
        }
        PreviewVideo.TransportControls.Margin = new Thickness(0);
        PreviewBar.HorizontalAlignment = HorizontalAlignment.Center;
        PreviewBar.VerticalAlignment = VerticalAlignment.Bottom;
        PreviewBar.Width = double.NaN;
        PreviewBar.Margin = new Thickness(0, 0, 0, 12);
        PreviewBar.CornerRadius = new CornerRadius(8);
        PreviewBar.Background = PreviewBarBackground;
    }

    private static readonly Microsoft.UI.Xaml.Media.Brush PreviewBarBackground
        = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0x80, 0, 0, 0));

    private void SetupTransport()
    {
        SetupVolumeButton();
        InsertTimeLabels();
        // デバイスキャストのボタンは使わない
        // （表示状態の切り替えで Visibility を戻されることがあるので、幅も 0 にして出なくする）
        // 再生／一時停止は、操作パネルの「<< 10秒」と「10秒 >>」の間のボタンに移した（テンプレートのものは隠す）
        foreach (var b in TransportButtons().Where(b => b.Name is "CastButton" or "PlayPauseButton" or "PlayPauseButtonOnLeft"))
        {
            b.Visibility = Visibility.Collapsed;
            b.MinWidth = 0; b.Width = 0; b.Opacity = 0; b.IsHitTestVisible = false;
        }
    }

    // シークバーの左に現在位置、右に全体の長さ。テンプレートの ProgressSlider を、[位置 | スライダー | 長さ] の Grid に差し替える。
    private Microsoft.UI.Xaml.Controls.TextBlock? _posText, _durText;
    private string _timeHost = "";
    private readonly Microsoft.UI.Xaml.DispatcherTimer _timeTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private void InsertTimeLabels()
    {
        if (_posText is not null) return; // 設定済み
        FrameworkElement? slider = null;
        var stack = new Stack<DependencyObject>();
        stack.Push(PreviewVideo.TransportControls);
        while (stack.Count > 0 && slider is null)
        {
            var node = stack.Pop();
            var n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < n; i++)
            {
                var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i);
                if (child is FrameworkElement { Name: "ProgressSlider" } fe) { slider = fe; break; }
                stack.Push(child);
            }
        }
        if (slider is null) return;
        var parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(slider);
        _timeHost = parent?.GetType().Name ?? "null";
        if (parent is not Microsoft.UI.Xaml.Controls.Panel panel) return;

        Microsoft.UI.Xaml.Controls.TextBlock Label(HorizontalAlignment align) => new()
        {
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = align, MinWidth = 28,
            TextAlignment = align == HorizontalAlignment.Left ? TextAlignment.Left : TextAlignment.Right,
            Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xC8, 0xC8, 0xC8)),
            Text = "0:00",
        };
        _posText = Label(HorizontalAlignment.Left);
        _durText = Label(HorizontalAlignment.Right);

        var index = panel.Children.IndexOf(slider);
        var row = Microsoft.UI.Xaml.Controls.Grid.GetRow(slider);
        var col = Microsoft.UI.Xaml.Controls.Grid.GetColumn(slider);
        var rs = Microsoft.UI.Xaml.Controls.Grid.GetRowSpan(slider);
        var cs = Microsoft.UI.Xaml.Controls.Grid.GetColumnSpan(slider);
        var v = slider.VerticalAlignment; var m = slider.Margin;
        panel.Children.RemoveAt(index);
        slider.Margin = new Thickness(4, 0, 4, 0);
        var host = new Microsoft.UI.Xaml.Controls.Grid { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = v, Margin = new Thickness(m.Left, m.Top, m.Right, m.Bottom) };
        host.ColumnDefinitions.Add(new Microsoft.UI.Xaml.Controls.ColumnDefinition { Width = GridLength.Auto });
        host.ColumnDefinitions.Add(new Microsoft.UI.Xaml.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        host.ColumnDefinitions.Add(new Microsoft.UI.Xaml.Controls.ColumnDefinition { Width = GridLength.Auto });
        Microsoft.UI.Xaml.Controls.Grid.SetColumn(_posText, 0);
        Microsoft.UI.Xaml.Controls.Grid.SetColumn(slider, 1);
        Microsoft.UI.Xaml.Controls.Grid.SetColumn(_durText, 2);
        host.Children.Add(_posText);
        host.Children.Add(slider);
        host.Children.Add(_durText);
        Microsoft.UI.Xaml.Controls.Grid.SetRow(host, row);
        Microsoft.UI.Xaml.Controls.Grid.SetColumn(host, col);
        Microsoft.UI.Xaml.Controls.Grid.SetRowSpan(host, rs);
        Microsoft.UI.Xaml.Controls.Grid.SetColumnSpan(host, cs);
        panel.Children.Insert(index, host);

        _timeTimer.Tick += (_, _) => UpdateTimeLabels();
        _timeTimer.Start();
    }

    private void UpdateTimeLabels()
    {
        BookmarkTick();
        UpdatePlayGlyph();
        if (_posText is null || _durText is null) return;
        if (!_videoMode || PreviewVideo.MediaPlayer is not { } player) { _posText.Text = _durText.Text = "0:00"; return; }
        var session = player.PlaybackSession;
        _posText.Text = FormatDuration(session.Position);
        _durText.Text = FormatDuration(session.NaturalDuration);
    }

    private void SetupVolumeButton()
    {
        var button = TransportButtons().FirstOrDefault(b => b.Name is "VolumeMuteButton") as Microsoft.UI.Xaml.Controls.Primitives.ButtonBase;
        if (button is null || ReferenceEquals(button, _volumeButton)) return; // 未生成、または設定済み

        _volumeButton = button;
        if (button is Microsoft.UI.Xaml.Controls.Button { Flyout: not null } b)
        {
            b.Flyout = null; // クリックで音量調整が開かないようにする（音量は常時表示のスライダー）
        }
        button.Click += (_, _) => ToggleMute();
        InsertVolumeSlider(button);
    }

    // 音量: ポップアップではなく、スピーカーの右に常時表示のスライダーを置く（シークバーはその分短くなる）。
    // ミュートと音量は、次の動画にも引き継ぐ（最初はミュート）。
    private bool _videoMuted = true;
    private double _videoVolume = 1;
    private Microsoft.UI.Xaml.Controls.Slider? _volumeSlider;
    private bool _syncingVolume;
    private string _volumeSliderHost = "";

    private void InsertVolumeSlider(Microsoft.UI.Xaml.Controls.Primitives.ButtonBase button)
    {
        var parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(button);
        _volumeSliderHost = parent?.GetType().Name ?? "null";
        if (parent is not Microsoft.UI.Xaml.Controls.Panel panel) return;
        var slider = new Microsoft.UI.Xaml.Controls.Slider
        {
            Minimum = 0, Maximum = 100, Width = 56, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 6, 0),
        };
        slider.ValueChanged += (_, e) =>
        {
            if (_syncingVolume) return;
            _videoVolume = e.NewValue / 100;
            if (PreviewVideo.MediaPlayer is { } p)
            {
                p.Volume = _videoVolume;
                if (_videoVolume > 0 && p.IsMuted) { p.IsMuted = false; _videoMuted = false; } // 音量を動かしたらミュート解除
            }
        };
        // ボタンと同じ場所（行・列・スパン）に、ボタン＋スライダーの横並びを置く
        var index = panel.Children.IndexOf(button);
        var row = Microsoft.UI.Xaml.Controls.Grid.GetRow(button);
        var col = Microsoft.UI.Xaml.Controls.Grid.GetColumn(button);
        var rs = Microsoft.UI.Xaml.Controls.Grid.GetRowSpan(button);
        var cs = Microsoft.UI.Xaml.Controls.Grid.GetColumnSpan(button);
        var h = button.HorizontalAlignment; var v = button.VerticalAlignment;
        panel.Children.RemoveAt(index);
        var host = new Microsoft.UI.Xaml.Controls.StackPanel { Orientation = Microsoft.UI.Xaml.Controls.Orientation.Horizontal, HorizontalAlignment = h, VerticalAlignment = v };
        host.Children.Add(button);
        host.Children.Add(slider);
        Microsoft.UI.Xaml.Controls.Grid.SetRow(host, row);
        Microsoft.UI.Xaml.Controls.Grid.SetColumn(host, col);
        Microsoft.UI.Xaml.Controls.Grid.SetRowSpan(host, rs);
        Microsoft.UI.Xaml.Controls.Grid.SetColumnSpan(host, cs);
        panel.Children.Insert(index, host);
        _volumeSlider = slider;
        SyncVolumeSlider();
    }

    private void SyncVolumeSlider()
    {
        if (_volumeSlider is null) return;
        _syncingVolume = true;
        _volumeSlider.Value = _videoVolume * 100;
        _syncingVolume = false;
    }

    private void ToggleMute()
    {
        if (PreviewVideo.MediaPlayer is not { } player) return;
        player.IsMuted = !player.IsMuted;
        _videoMuted = player.IsMuted;
    }

    /// <summary>音量を5%ずつ変える（ホイール）。ミュート中は音量0とみなし、上げると5%から鳴らす（急に大きな音を出さない）。</summary>
    private bool StepVolume(int dir)
    {
        if (PreviewVideo.MediaPlayer is not { } player) return false;
        if (player.IsMuted && dir < 0) return true;
        var volume = Math.Clamp((player.IsMuted ? 0 : _videoVolume) + dir * 0.05, 0, 1);
        _videoVolume = volume;
        player.Volume = volume;
        player.IsMuted = _videoMuted = false;
        SyncVolumeSlider();
        return true;
    }

    private static string? TooltipText(FrameworkElement b)
        => Microsoft.UI.Xaml.Controls.ToolTipService.GetToolTip(b) switch { Microsoft.UI.Xaml.Controls.ToolTip t => t.Content?.ToString(), var o => o?.ToString() };

    private IEnumerable<FrameworkElement> TransportButtons()
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(PreviewVideo.TransportControls);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            var n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < n; i++)
            {
                var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i);
                if (child is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase bb) yield return bb;
                stack.Push(child);
            }
        }
    }
}
