using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;
using Windows.Foundation;

namespace Tabridge;

// 右ドラッグ: ファイル一覧の行を右ボタンでドラッグし、離した所に「ここにコピー／ここに移動／キャンセル」のメニューを出す（エクスプローラーと同じ）。
// ListView のドラッグは左ボタンでしか始まらないので、右ボタンの動きを自前で見て、動いたら Windows 標準のドラッグ（ShellDrag）を始める。
// WinUI の StartDragAsync は使わない: ボタンを離したとき「ボタンなし」の DragOver をもう1回送ってから落とすので、
// デスクトップやエクスプローラーが普通の左ドロップとみなし、メニューを出さずに移動してしまう。
// アプリ内のドロップ先の判定・移動／コピーの実処理は左ドラッグと共通（MainWindow.DragDrop.cs）。
public sealed partial class MainWindow
{
    private bool _rightArmed, _rightDrag;
    private Func<Task>? _afterRightDrag; // ドラッグが終わってから行う処理（アプリ内に落としたときのメニュー）
    private Point _rightStart;
    private FileEntry? _rightEntry;

    private void InitRightDrag()
    {
        FileList.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(RightDrag_Pressed), true);
        FileList.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(RightDrag_Moved), true);
        FileList.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(RightDrag_Released), true);
    }

    /// <summary>この DragOver／Drop は右ボタンのドラッグか。</summary>
    private bool IsRightDrag(DragEventArgs e)
        => _rightDrag || e.Modifiers.HasFlag(DragDropModifiers.RightButton) || (_dragPaths is null && _externalRightDrag);

    // 他のアプリからのドラッグは、Drop の時点ではボタンが離れていて分からないので、DragOver のたびに覚えておく
    private bool _externalRightDrag;

    private void RightDrag_Pressed(object sender, PointerRoutedEventArgs e)
    {
        _rightArmed = false;
        if (_rightDrag) return; // ドラッグ中の押し直し（ShellDrag）で、もう1つ始めない
        var point = e.GetCurrentPoint(FileList);
        if (!point.Properties.IsRightButtonPressed || point.Properties.IsLeftButtonPressed) return;
        if (IsVirtualView(CurrentState?.Path) || _editing is not null) return;
        var entry = EntryAt(e.GetCurrentPoint(Root).Position);
        if (entry is null) return;
        _rightArmed = true;
        _rightStart = point.Position;
        _rightEntry = entry;
    }

    private void RightDrag_Moved(object sender, PointerRoutedEventArgs e)
    {
        if (!_rightArmed) return;
        var point = e.GetCurrentPoint(FileList);
        if (!point.Properties.IsRightButtonPressed) { _rightArmed = false; return; }
        if (Math.Abs(point.Position.X - _rightStart.X) < 8 && Math.Abs(point.Position.Y - _rightStart.Y) < 8) return;
        _rightArmed = false;
        BeginRightDrag();
    }

    private void RightDrag_Released(object sender, PointerRoutedEventArgs e) => _rightArmed = false;

    private void BeginRightDrag()
    {
        if (_rightEntry is null) return;
        // 選択済みの項目の上から始めたら今の選択全体、そうでなければその項目だけ
        if (!FileList.SelectedItems.Contains(_rightEntry))
        {
            FileList.SelectedItems.Clear();
            FileList.SelectedItems.Add(_rightEntry);
        }
        var paths = FileList.SelectedItems.OfType<FileEntry>().Select(x => x.FullPath).ToList();
        _dragPaths = paths;
        _rightDrag = true;
        FolderTabs.CanReorderTabs = false;
        GroupTabs.CanReorderTabs = false;
        // ドラッグはボタンを離すまで戻らないので、ポインターのイベントの処理を抜けてから始める
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                if (!ShellDrag.RightDrag(hwnd, paths, out var dropAt))
                    StatusText.Text = "右ドラッグを始められませんでした";
                else if (dropAt is { } at && PointInWindow(hwnd, at.X, at.Y) is { } position)
                    PrepareRightDrop(paths, position);
            }
            finally
            {
                // アプリ内へのドロップの処理が _dragPaths を読み終えてから片付ける
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
                {
                    EndRightDrag();
                    var after = _afterRightDrag;
                    _afterRightDrag = null;
                    if (after is not null) await after();
                });
            }
        });
    }

    // アプリ内に落としたかは、離した位置から自分で調べる。XAML の DragOver／Drop は当てにしない:
    // ツリーやタブの上へ素早く動かすと、最後の位置が通知されないまま離したことになり、何も起きなかった
    private void PrepareRightDrop(List<string> sources, Point position)
    {
        var dest = DropTargetAt(position).Path;
        if (dest is null || IsVirtualView(dest)) return;
        var movable = sources.Where(p => FileOperations.IsMeaningful(p, dest, move: false)).ToList();
        if (movable.Count > 0) _afterRightDrag = () => AskAndTransferAsync(movable, dest, position);
    }

    /// <summary>画面の座標がこのウィンドウの中身の上なら、XAML の座標にする（他のアプリの上なら null）。</summary>
    private Point? PointInWindow(IntPtr hwnd, int x, int y)
    {
        var point = new NativePoint { X = x, Y = y };
        if (GetAncestor(WindowFromPoint(point), 2 /* GA_ROOT */) != hwnd || !ScreenToClient(hwnd, ref point)) return null;
        var scale = Root.XamlRoot.RasterizationScale;
        return new Point(point.X / scale, point.Y / scale);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(NativePoint point);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd, ref NativePoint point);

    private void EndRightDrag()
    {
        if (!_rightDrag) return;
        _rightDrag = false;
        _dragPaths = null;
        FolderTabs.CanReorderTabs = true;
        GroupTabs.CanReorderTabs = true;
        UnlockTabReorderAfterExternalDrag();
        StopTabHover();
        ClearDropMark();
    }

    /// <summary>離した所にメニューを出し、コピー（false）／移動（true）／取り消し（null）を返す。</summary>
    private Task<bool?> AskCopyOrMoveAsync(Point position, bool canMove)
    {
        var tcs = new TaskCompletionSource<bool?>();
        var flyout = new MenuFlyout();
        var copy = new MenuFlyoutItem { Text = "ここにコピー(C)", Icon = new SymbolIcon(Symbol.Copy) };
        var move = new MenuFlyoutItem { Text = "ここに移動(M)", Icon = new SymbolIcon(Symbol.MoveToFolder), IsEnabled = canMove };
        var cancel = new MenuFlyoutItem { Text = "キャンセル", Icon = new SymbolIcon(Symbol.Cancel) };
        copy.Click += (_, _) => tcs.TrySetResult(false);
        move.Click += (_, _) => tcs.TrySetResult(true);
        cancel.Click += (_, _) => tcs.TrySetResult(null);
        flyout.Items.Add(copy);
        flyout.Items.Add(move);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(cancel);
        // 項目のクリックより先に Closed が来ても取り消しにならないよう、閉じた後の判定は少し遅らせる
        flyout.Closed += (_, _) => DispatcherQueue.TryEnqueue(() => tcs.TrySetResult(null));
        _pendingDropMenu = tcs;
        flyout.ShowAt(Root, new FlyoutShowOptions { Position = position });
        return tcs.Task;
    }

    private TaskCompletionSource<bool?>? _pendingDropMenu;

    // ---- テストモード用 ----

    /// <summary>右ドラッグのメニューを実際に出し、選んだことにして結果を返す（"copy" / "move" / "cancel"。選べない項目は無効）。</summary>
    internal async Task<object> TestDropMenuAsync(string choice, bool canMove)
    {
        var ask = AskCopyOrMoveAsync(new Point(200, 200), canMove);
        await Task.Delay(300);
        var shown = _pendingDropMenu is { Task.IsCompleted: false };
        _pendingDropMenu?.TrySetResult(choice switch { "copy" => false, "move" => true, _ => null });
        var result = await ask;
        return new { shown, result = result is null ? "cancel" : result.Value ? "move" : "copy" };
    }
}
