using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Tabridge;

/// <summary>作業グループのタブは画面の下端にあるため、TabView ごと上下反転して形（丸い角・足）を下向きに合わせている。
/// その反転でさかさまになる中身（アイコン・見出し・×）を、タブ1つずつ元に戻す。</summary>
internal static class GroupTabFlip
{
    public static void Unflip(TabViewItem item)
    {
        // TabContainer（アイコン・見出し・×を載せた Grid）だけを元に戻す。背景の形（SelectedBackgroundPath など）は反転したまま
        if (Find(item, "TabContainer") is { } box)
        {
            box.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            box.RenderTransform = new ScaleTransform { ScaleY = -1 };
        }
    }

    private static FrameworkElement? Find(DependencyObject o, string name)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var c = VisualTreeHelper.GetChild(o, i);
            if (c is FrameworkElement fe && fe.Name == name) return fe;
            if (Find(c, name) is { } r) return r;
        }
        return null;
    }
}
