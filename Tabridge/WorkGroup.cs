using Microsoft.UI.Xaml.Controls;

namespace Tabridge;

/// <summary>作業グループ。切替時に退避しておくフォルダタブ群と選択中タブを持つ。</summary>
public sealed class WorkGroup
{
    public List<TabViewItem> Tabs { get; } = new();
    public TabViewItem? Selected { get; set; }
    /// <summary>タブの色（"#RRGGBB"。null＝色なし）。</summary>
    public string? Color { get; set; }
    /// <summary>タブのアイコン（Segoe Fluent Icons の1文字。null＝既定のライブラリ）。</summary>
    public string? Icon { get; set; }
}
