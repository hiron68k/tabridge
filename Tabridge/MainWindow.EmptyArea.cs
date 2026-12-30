using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Tabridge;

// 一覧の空き領域（行の外）のクリックで選択を外す。呼び出しは FileList の PointerPressed（MainWindow.Rename.cs の FileList_PointerPressedForRename）から。
public sealed partial class MainWindow
{
    /// <summary>
    /// ファイルのない所（行の外）のクリックで、選択を外す。左クリックは Ctrl/Shift なしのときだけ（Ctrl+クリックは選択の追加・解除の操作）。
    /// 右クリック・中クリックは常に外す（右クリックで出るのはフォルダーのメニューなので、行が選択されたままだと紛らわしい）。
    /// </summary>
    private bool HandleEmptyAreaPress(Windows.Foundation.Point position, bool left, bool right, bool middle, bool ctrl, bool shift)
    {
        var applies = right || middle || (left && !ctrl && !shift);
        return applies && ClearSelectionIfEmptyArea(position);
    }

    /// <summary>座標の下に行もスクロールバーも無ければ、一覧の選択を外す。外したら true。</summary>
    private bool ClearSelectionIfEmptyArea(Windows.Foundation.Point position)
    {
        if (FileList.SelectedItems.Count == 0) return false;
        foreach (var element in VisualTreeHelper.FindElementsInHostCoordinates(position, Root))
            for (DependencyObject? o = element; o is not null; o = VisualTreeHelper.GetParent(o))
                if (o is ListViewItem or Microsoft.UI.Xaml.Controls.Primitives.ScrollBar)
                    return false;
        FileList.SelectedItems.Clear();
        return true;
    }

    /// <summary>
    /// 一覧の「ファイルのない所」をクリックしたのと同じ（実際の当たり判定を通る）。
    /// below=true は最後の行より下の空き、false は行の右端（サイズ列より右）。行がない所が無ければ false。
    /// </summary>
    internal bool TestClickEmpty(bool below, string button = "left", bool ctrl = false)
    {
        var origin = FileList.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0));
        var width = FileList.ActualWidth;
        var height = FileList.ActualHeight;
        var point = below
            ? new Windows.Foundation.Point(origin.X + width / 2, origin.Y + height - 6)
            : new Windows.Foundation.Point(origin.X + width - 40, origin.Y + 14);
        return HandleEmptyAreaPress(point, button == "left", button == "right", button == "middle", ctrl, shift: false);
    }
}
