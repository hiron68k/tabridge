using System.ComponentModel;

namespace Tabridge;

/// <summary>ビューアモード（アイコン表示）のタイルの大きさ（Root.Resources の "ViewerMetrics"）。タイルのテンプレートがバインドする。</summary>
public sealed class ViewerMetrics : INotifyPropertyChanged
{
    /// <summary>0=大、1=中。</summary>
    private int _level;

    public int Level
    {
        get => _level;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (_level == value) return;
            _level = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    public double TileWidth => _level == 0 ? 232 : 168;

    /// <summary>画像（サムネイル）の表示領域の高さ・取得する大きさ（px）。</summary>
    public double ImageSize => _level == 0 ? 192 : 128;

    public event PropertyChangedEventHandler? PropertyChanged;
}
