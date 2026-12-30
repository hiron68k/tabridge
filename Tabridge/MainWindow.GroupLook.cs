using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Tabridge;

// 作業グループの色分けとアイコン: グループのタブの右クリックメニューの「色」「アイコン」で選ぶ。
// 色はアイコンの色とタブの下地（薄く）に、アイコンは Segoe Fluent Icons の1文字。WorkGroup.Color / Icon に持ち、設定に保存する。
public sealed partial class MainWindow
{
    internal static readonly (string Name, string Hex)[] GroupColors =
    {
        ("赤", "#E5484D"), ("オレンジ", "#F76B15"), ("黄", "#FFC53D"), ("緑", "#46A758"),
        ("青", "#0090FF"), ("紫", "#8E4EC6"), ("ピンク", "#E93D82"),
    };

    internal static readonly (string Name, string Glyph)[] GroupIcons =
    {
        ("ライブラリ（既定）", "\uE8F1"), ("フォルダー", "\uE8B7"), ("ホーム", "\uE80F"), ("仕事", "\uE821"),
        ("星", "\uE734"), ("ハート", "\uEB51"), ("写真", "\uE91B"), ("動画", "\uE714"), ("音楽", "\uE8D6"),
        ("ゲーム", "\uE7FC"), ("メール", "\uE715"), ("予定", "\uE787"), ("ダウンロード", "\uE896"), ("地球", "\uE774"), ("タグ", "\uE8EC"),
    };

    private static Windows.UI.Color ParseColor(string hex)
        => Windows.UI.Color.FromArgb(0xFF, Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));

    /// <summary>グループのタブの見た目（アイコンとその色、下地）を WorkGroup の値に合わせる。</summary>
    private static void ApplyGroupLook(TabViewItem item)
    {
        if (item.Tag is not WorkGroup group) return;
        var source = new FontIconSource { Glyph = group.Icon ?? GroupIcons[0].Glyph, FontFamily = new FontFamily("Segoe Fluent Icons") };
        if (group.Color is { } hex)
        {
            var c = ParseColor(hex);
            source.Foreground = new SolidColorBrush(c);
            item.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x40, c.R, c.G, c.B));
        }
        else
        {
            item.ClearValue(Control.BackgroundProperty);
        }
        item.IconSource = source;
    }

    /// <summary>ウィンドウ左上に、いま開いているグループの名前（色があればその色）を出す。</summary>
    private void UpdateGroupTitle()
    {
        if (GroupTabs.SelectedItem is not TabViewItem tab) { GroupTitle.Text = ""; return; }
        GroupTitle.Text = GroupName(tab);
        GroupTitleIcon.Glyph = (tab.Tag as WorkGroup)?.Icon ?? GroupIcons[0].Glyph;
        if ((tab.Tag as WorkGroup)?.Color is { } hex)
        {
            GroupTitle.Foreground = GroupTitleIcon.Foreground = new SolidColorBrush(ParseColor(hex));
        }
        else
        {
            GroupTitle.ClearValue(TextBlock.ForegroundProperty);
            GroupTitleIcon.ClearValue(FontIcon.ForegroundProperty);
        }
    }

    private void SetGroupColor(TabViewItem tab, string? hex)
    {
        if (tab.Tag is not WorkGroup group) return;
        group.Color = hex;
        ApplyGroupLook(tab);
        UpdateGroupTitle();
        ScheduleSave();
    }

    private void SetGroupIcon(TabViewItem tab, string? glyph)
    {
        if (tab.Tag is not WorkGroup group) return;
        group.Icon = glyph == GroupIcons[0].Glyph ? null : glyph;
        ApplyGroupLook(tab);
        UpdateGroupTitle();
        ScheduleSave();
    }

    private MenuFlyoutSubItem BuildGroupColorMenu(TabViewItem tab)
    {
        var sub = new MenuFlyoutSubItem { Text = "色", Icon = new FontIcon { Glyph = "\uE790", FontFamily = new FontFamily("Segoe Fluent Icons") } };
        var current = (tab.Tag as WorkGroup)?.Color;
        var none = new MenuFlyoutItem { Text = "なし" };
        none.Click += (_, _) => SetGroupColor(tab, null);
        sub.Items.Add(none);
        foreach (var (name, hex) in GroupColors)
        {
            var item = new MenuFlyoutItem
            {
                Text = name + (string.Equals(current, hex, StringComparison.OrdinalIgnoreCase) ? "  ✓" : ""),
                Icon = new FontIcon { Glyph = "\uEA3B", FontFamily = new FontFamily("Segoe Fluent Icons"), Foreground = new SolidColorBrush(ParseColor(hex)) }, // 塗りつぶした丸（● はアイコン用フォントに無く、四角で出た）
            };
            var h = hex;
            item.Click += (_, _) => SetGroupColor(tab, h);
            sub.Items.Add(item);
        }
        return sub;
    }

    private MenuFlyoutSubItem BuildGroupIconMenu(TabViewItem tab)
    {
        var sub = new MenuFlyoutSubItem { Text = "アイコン", Icon = new FontIcon { Glyph = "\uE8F1", FontFamily = new FontFamily("Segoe Fluent Icons") } };
        var current = (tab.Tag as WorkGroup)?.Icon ?? GroupIcons[0].Glyph;
        foreach (var (name, glyph) in GroupIcons)
        {
            var item = new MenuFlyoutItem
            {
                Text = name + (glyph == current ? "  ✓" : ""),
                Icon = new FontIcon { Glyph = glyph, FontFamily = new FontFamily("Segoe Fluent Icons") },
            };
            var g = glyph;
            item.Click += (_, _) => SetGroupIcon(tab, g);
            sub.Items.Add(item);
        }
        return sub;
    }

    // ---- テストモード用 ----

    /// <summary>index 番目のグループに色（名前。"none"＝なし）とアイコン（番号。省略＝そのまま）を設定する。</summary>
    internal bool TestGroupLook(int index, string? color, int? icon)
    {
        if (GroupTabs.TabItems.ElementAtOrDefault(index) is not TabViewItem tab) return false;
        if (color is not null)
            SetGroupColor(tab, color == "none" ? null : GroupColors.FirstOrDefault(c => c.Name == color).Hex ?? color);
        if (icon is { } i && i >= 0 && i < GroupIcons.Length) SetGroupIcon(tab, GroupIcons[i].Glyph);
        return true;
    }

    internal object TestGroupLookState() => GroupTabs.TabItems.OfType<TabViewItem>().Select(t => new
    {
        color = (t.Tag as WorkGroup)?.Color,
        icon = (t.Tag as WorkGroup)?.Icon,
        glyph = (t.IconSource as FontIconSource)?.Glyph,
        iconColor = ((t.IconSource as FontIconSource)?.Foreground as SolidColorBrush)?.Color.ToString(),
        background = (t.Background as SolidColorBrush)?.Color.ToString(),
    }).ToList();

    /// <summary>グループのタブの右クリックメニューの項目名（色・アイコンの子項目まで）。</summary>
    internal List<string> TestGroupMenu(int index)
    {
        var list = new List<string>();
        if (GroupTabs.TabItems.ElementAtOrDefault(index) is not TabViewItem tab) return list;
        foreach (var sub in new[] { BuildGroupColorMenu(tab), BuildGroupIconMenu(tab) })
        {
            list.Add(sub.Text);
            list.AddRange(sub.Items.OfType<MenuFlyoutItem>().Select(i => "  " + i.Text));
        }
        return list;
    }
}
