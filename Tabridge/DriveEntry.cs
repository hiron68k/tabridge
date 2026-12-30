using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Tabridge;

/// <summary>「PC」ビューのドライブ1台分のタイル。</summary>
public sealed class DriveEntry : INotifyPropertyChanged
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public bool IsReady { get; init; }
    /// <summary>覚えているが未接続のネットワークドライブ。開くとつなぎ直す。</summary>
    public bool IsDisconnected { get; init; }
    /// <summary>ドライブではないシェルの項目（機器・ネットワークの場所）。Path はシェルの解析名。</summary>
    public bool IsShellItem { get; init; }

    /// <summary>容量バーを出せるか（準備ができていて容量が分かる）。</summary>
    public bool HasBar { get; init; }
    public double UsedPercent { get; init; }
    /// <summary>空きが1割未満。バーを赤にする（エクスプローラーと同じ）。</summary>
    public bool Critical { get; init; }
    public string FreeText { get; init; } = "";

    public GridLength UsedLength => new(Math.Max(UsedPercent, 0.001), GridUnitType.Star);
    public GridLength FreeLength => new(Math.Max(100 - UsedPercent, 0.001), GridUnitType.Star);
    public Visibility FreeTextVisibility => FreeText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HasBarVisibility => HasBar ? Visibility.Visible : Visibility.Collapsed;
    public Visibility BarVisibility => HasBar && !Critical ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CriticalBarVisibility => HasBar && Critical ? Visibility.Visible : Visibility.Collapsed;

    private ImageSource? _icon;

    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GlyphVisibility)));
        }
    }

    public Visibility GlyphVisibility => _icon is null ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>容量の表記。エクスプローラーと同じく有効数字3桁（1.81 TB、88.8 GB、468 GB）。</summary>
    public static string FormatCapacity(long bytes)
    {
        string[] units = ["バイト", "KB", "MB", "GB", "TB", "PB"];
        double v = bytes;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        var format = i == 0 ? "0" : v < 10 ? "0.00" : v < 100 ? "0.0" : "0";
        return $"{v.ToString(format, System.Globalization.CultureInfo.InvariantCulture)} {units[i]}";
    }
}
