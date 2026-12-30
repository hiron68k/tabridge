using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Tabridge;

// 名前のその場変更。一覧の行の名前を TextBox に差し替えて編集する（エクスプローラーと同じ操作）。
//  - 右クリックの「名前の変更」、F2、選択済みの名前をゆっくり2回クリック、のどれでも開始。
//  - Enter、フォーカスが外れる、編集欄の外を押す（同じ行の別の列も）で確定、Esc で取り消し。
//  - クリックで始めるのは、一覧を操作中のときだけ。別のウィンドウ・ツリー・プレビューなどから一覧へ戻る最初のクリックでは始めない。
public sealed partial class MainWindow
{
    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();

    private FileEntry? _editing;
    private TextBox? _editBox;
    private bool _selectionChangedSincePress;   // 直前の押下以降に選択が変わったか
    private bool _pressChangedSelection;        // 今回のクリックで選択が変わったか
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _renameTimer;
    private long _listPressAt;       // 一覧を押した時刻
    private long _listFocusAt;       // フォーカスが一覧の外から一覧へ来た時刻
    private long _activatedAt;       // 別のウィンドウから戻ってきた時刻
    private bool _deactivated;
    private bool _pressedOutsideList; // 直前に押したのが一覧の外
    private bool _returningToList;    // 今回のクリックは、一覧の外から戻る最初のもの

    private void InitRename()
    {
        FileList.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(FileList_PointerPressedForRename), true);
        FileList.SelectionChanged += (_, _) => _selectionChangedSincePress = true;
        FileList.GettingFocus += (_, e) =>
        {
            if (e.OldFocusedElement is not DependencyObject old || !IsInside(old, FileList)) _listFocusAt = Environment.TickCount64;
        };
        // 一覧の処理より後に届くので、一覧側では「ひとつ前の押下」の値が読める
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            _pressedOutsideList = e.OriginalSource is not DependencyObject source || !IsInside(source, FileList);
            if (_pressedOutsideList) CancelPendingRename();
            // 編集欄の外を押したら確定する。同じ行の別の列を押してもフォーカスは行の中に残るので、LostFocus では終わらない
            // 別の行を押して確定したときは、押した行を選んだままにする（変更した項目は追いかけない）
            if (_editBox is { } box && (e.OriginalSource is not DependencyObject pressed || !IsInside(pressed, box)))
                EndRename(commit: true, OtherRowPath(e.OriginalSource as DependencyObject, _editing), IsDown(VirtualKey.Control));
        }), true);
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated) { _deactivated = true; CancelPendingRename(); }
            else if (_deactivated) { _deactivated = false; _activatedAt = Environment.TickCount64; }
        };
    }

    /// <summary>編集中の行とは別の行を押していれば、その項目のパス。</summary>
    private static string? OtherRowPath(DependencyObject? source, FileEntry? editing)
    {
        for (var o = source; o is not null; o = VisualTreeHelper.GetParent(o))
            if (o is ListViewItem { Content: FileEntry entry }) return entry != editing ? entry.FullPath : null;
        return null;
    }

    private void FileList_PointerPressedForRename(object sender, PointerRoutedEventArgs e)
    {
        // 行の処理（選択の変更）→ここ、の順で届くので、ここで「今回のクリックで選択が変わったか」を確定する
        _pressChangedSelection = _selectionChangedSincePress;
        _selectionChangedSincePress = false;
        _listPressAt = Environment.TickCount64;
        _returningToList = _pressedOutsideList;

        var point = e.GetCurrentPoint(Root);
        var p = point.Properties;
        var ctrl = IsDown(VirtualKey.Control);
        var shift = IsDown(VirtualKey.Shift);
        HandleEmptyAreaPress(point.Position, p.IsLeftButtonPressed, p.IsRightButtonPressed, p.IsMiddleButtonPressed, ctrl, shift);
        if (p.IsLeftButtonPressed) TryBeginBand(point.Position, e.GetCurrentPoint(FileList).Position, ctrl, shift, e.Pointer);
    }

    private void FileList_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (_editing is not null || BandJustEnded()) return;
        var changed = _pressChangedSelection || _selectionChangedSincePress;
        _pressChangedSelection = false;
        _selectionChangedSincePress = false;

        // 選択済みの1件の「名前」をもう一度クリックしたときだけ、ダブルクリックの間隔を待ってから編集を始める
        // 一覧へ戻ってきた最初のクリックは、選んでいる項目でも名前の変更にしない
        if (_returningToList || _listFocusAt >= _listPressAt - 100 || Math.Abs(_listPressAt - _activatedAt) < 500) return;
        if (changed || FileList.SelectedItems.Count != 1 || FileList.SelectedItem is not FileEntry entry) return;
        if (!IsOnNameText(e.GetPosition(Root), entry)) return;
        ScheduleRename(entry);
    }

    private bool IsOnNameText(Windows.Foundation.Point position, FileEntry entry)
    {
        foreach (var element in VisualTreeHelper.FindElementsInHostCoordinates(position, Root))
            if (element is TextBlock { Name: "NameText" } tb && tb.DataContext == entry)
                return true;
        return false;
    }

    /// <summary>ダブルクリックの間隔だけ待ち、その間にダブルクリック（＝開く）が来なければ編集を始める。</summary>
    internal void ScheduleRename(FileEntry entry)
    {
        CancelPendingRename();
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(GetDoubleClickTime() + 50);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            _renameTimer = null;
            if (FileList.SelectedItem == entry) BeginRename(entry);
        };
        _renameTimer = timer;
        timer.Start();
    }

    private void CancelPendingRename()
    {
        _renameTimer?.Stop();
        _renameTimer = null;
    }

    private static bool IsInsideTextBox(object? source)
    {
        for (var o = source as DependencyObject; o is not null; o = VisualTreeHelper.GetParent(o))
            if (o is TextBox) return true;
        return false;
    }

    private void FileList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.F2 && _editing is null && !IsInsideTextBox(e.OriginalSource))
        {
            e.Handled = true;
            BeginRenameSelected();
        }
    }

    /// <summary>選択中の1件の名前を編集する（F2）。</summary>
    internal bool BeginRenameSelected()
        => FileList.SelectedItems.Count == 1 && BeginRename(FileList.SelectedItem as FileEntry);

    /// <summary>その行の名前を編集状態にする。拡張子を除いた部分を選んでおく。</summary>
    internal bool BeginRename(FileEntry? entry)
    {
        if (entry is null) return false;
        CancelPendingRename();
        EndRename(commit: true);

        FileList.ScrollIntoView(entry);
        FileList.UpdateLayout();
        if (FileList.ContainerFromItem(entry) is not ListViewItem container) return false;

        entry.IsEditing = true;
        var box = FindNamed<TextBox>(container, "NameEdit");
        if (box is null)
        {
            entry.IsEditing = false;
            return false;
        }

        box.Text = entry.Name;
        box.KeyDown += EditBox_KeyDown;
        box.LostFocus += EditBox_LostFocus;
        _editing = entry;
        _editBox = box;

        box.UpdateLayout();
        box.Focus(FocusState.Programmatic);
        var stem = entry.IsDirectory ? entry.Name : Path.GetFileNameWithoutExtension(entry.Name);
        box.Select(0, stem.Length);
        return true;
    }

    private void EditBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) { e.Handled = true; EndRename(commit: true); }
        else if (e.Key == VirtualKey.Escape) { e.Handled = true; EndRename(commit: false); }
    }

    private void EditBox_LostFocus(object sender, RoutedEventArgs e) => EndRename(commit: true);

    /// <summary>編集を終える。commit なら名前を変更する（変わっていなければ何もしない）。
    /// clicked は確定のときに押した別の行。null なら変更した項目を選んで追随し、あれば押した行を選ぶ
    /// （addRenamed なら変更した項目も選んだままにする＝Ctrl）。</summary>
    internal void EndRename(bool commit, string? clicked = null, bool addRenamed = false)
    {
        var entry = _editing;
        var box = _editBox;
        if (entry is null || box is null) return;

        // 先に状態を空にして、フォーカス移動による LostFocus からの再入を防ぐ
        _editing = null;
        _editBox = null;
        box.KeyDown -= EditBox_KeyDown;
        box.LostFocus -= EditBox_LostFocus;

        var text = box.Text.Trim();
        entry.IsEditing = false;

        if (commit && text.Length > 0 && text != entry.Name)
            RenameTo(entry.FullPath, text, clicked, addRenamed);   // 成功すると一覧を読み直して選び直す
        else
            FileList.Focus(FocusState.Programmatic);
    }

    private static T? FindNamed<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T fe && fe.Name == name) return fe;
            if (FindNamed<T>(child, name) is { } found) return found;
        }
        return null;
    }

    // ---- テストモード用 ----

    internal string? TestEditingName => _editing?.Name;
    internal string? TestEditText => _editBox?.Text;
    internal bool TestBeginRename(string? name)
        => name is null ? BeginRenameSelected()
            : BeginRename((FileList.ItemsSource as IEnumerable<FileEntry>)?.FirstOrDefault(e => e.Name == name));
    internal void TestEditCommit(string? other)
        => EndRename(commit: true, (FileList.ItemsSource as IEnumerable<FileEntry>)?.FirstOrDefault(e => e.Name == other)?.FullPath);
    internal void TestEditSetText(string text) { if (_editBox is not null) _editBox.Text = text; }
    internal bool TestIsRenamePending => _renameTimer is not null;
    /// <summary>選択済みの名前を（ゆっくり）クリックしたのと同じ。ダブルクリックの間隔を待ってから編集を始める。</summary>
    internal bool TestSlowClick(string name)
    {
        var entry = (FileList.ItemsSource as IEnumerable<FileEntry>)?.FirstOrDefault(e => e.Name == name);
        if (entry is null || FileList.SelectedItems.Count != 1 || FileList.SelectedItem != entry) return false;
        ScheduleRename(entry);
        return true;
    }
    internal void TestCancelPending() => CancelPendingRename();

}
