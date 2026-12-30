using System.ComponentModel;

namespace Tabridge;

/// <summary>一覧・ツリーの項目テンプレートが文字の大きさをバインドするための値（Root.Resources の "AppFont"）。コンテナーは FontSize を継承しないため。</summary>
public sealed class AppFont : INotifyPropertyChanged
{
    public static AppFont? Current { get; private set; }
    public AppFont() => Current = this;

    private double _size = 14;

    public double Size
    {
        get => _size;
        set
        {
            if (_size == value) return;
            _size = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null)); // 文字から決まる寸法もまとめて
        }
    }

    // 文字の大きさに合わせる寸法（小・中・大）
    private double Pick(double small, double middle, double large) => _size < 14 ? small : _size > 14 ? large : middle;

    /// <summary>詳細表示の行の高さ。</summary>
    public double RowHeight => Pick(24, 28, 34);
    /// <summary>名前の編集欄の高さ（行に収める）。</summary>
    public double EditHeight => Pick(22, 24, 30);
    /// <summary>ツリーの行の高さ。</summary>
    public double TreeRowHeight => Pick(28, 32, 38);
    /// <summary>ツリーの行の中身の高さ（TreeViewItem が上下に計12足す）。</summary>
    public double TreeContentHeight => TreeRowHeight - 12;
    public double TreeEditHeight => Pick(20, 24, 26);
    /// <summary>「PC」ビューのタイル。どのタイルも同じ大きさにする（中身の量で変わらないように）。</summary>
    public double PcTileWidth => Pick(300, 300, 360);
    public double PcTileHeight => Pick(58, 64, 78);
    /// <summary>「PC」ビューの空き容量の文字。</summary>
    public double SmallSize => _size - 2;

    public event PropertyChangedEventHandler? PropertyChanged;
}
