using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace Tabridge;

// キーボード操作（エクスプローラーと同じ割り当て）。
//   一覧の選択に対して:         Ctrl+C/X（コピー・切り取り）、Delete（ごみ箱へ）。ツリーにフォーカスがあるとき以外は効く
//   一覧にフォーカスがあるとき: Enter（開く）、F2（名前の変更。Rename.cs）
//   どこでも:                   Ctrl+V（今のフォルダーへ貼り付け）、Ctrl+Z（元に戻す）、Ctrl+Y / Ctrl+Shift+Z（やり直す。Undo.cs）、Ctrl+T/W（タブの追加・閉じる）、
//                               Ctrl+=/Ctrl+-/Ctrl+0 と Ctrl+ホイール（文字の大きさ。FontSize.cs）、Alt+←/→/↑（戻る・進む・上へ）、Backspace（戻る）、F5（更新）、Ctrl+L / F4（アドレス欄へ）
// 文字を入力するテキストボックスにフォーカスがあるときは、何もしない（コピーや Backspace は文字入力のもの）。
public sealed partial class MainWindow
{
    private void InitKeys()
    {
        Root.KeyDown += Root_KeyDown;
        // スペース（動画の一時停止ON/OFF）は、フォーカス中のボタンより先に受ける（先に渡すとボタンも押されて二重になる）
        Root.PreviewKeyDown += (_, e) =>
        {
            _keyWasShortcut = false;
            if (e.Key == VirtualKey.Space && HandleShortcut(VirtualKey.Space, false, false, false, ignoreFocus: false))
            {
                e.Handled = true;
                _keyWasShortcut = true;
            }
            // Alt+←/→/↑ も先に受ける（一覧・ツリーにフォーカスがあると、矢印キーを中で使ってしまい、下の KeyDown まで届かない）
            if (e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up && IsDown(VirtualKey.Menu) && !IsDown(VirtualKey.Control)
                && HandleShortcut(e.Key, false, IsDown(VirtualKey.Shift), true, ignoreFocus: false))
            {
                e.Handled = true;
                _keyWasShortcut = true;
            }
        };
    }

    private void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled) return;
        if (HandleShortcut(e.Key, IsDown(VirtualKey.Control), IsDown(VirtualKey.Shift), IsDown(VirtualKey.Menu), ignoreFocus: false, win: IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows)))
        {
            e.Handled = true;
            _keyWasShortcut = true;
        }
    }

    private static bool IsDown(VirtualKey key)
        => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    /// <summary>フォーカスが、指定の要素の中にあるか。</summary>
    private bool FocusIsIn(UIElement container)
    {
        for (var o = FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject; o is not null; o = VisualTreeHelper.GetParent(o))
            if (o == container) return true;
        return false;
    }

    private bool FocusIsInTextBox()
        => FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox or RichEditBox or PasswordBox or AutoSuggestBox;

    /// <summary>
    /// ショートカットを処理する。処理したら true。ignoreFocus は、テストモード用（フォーカスに関係なく一覧への操作として扱う）。
    /// </summary>
    internal bool HandleShortcut(VirtualKey key, bool ctrl, bool shift, bool alt, bool ignoreFocus, bool win = false)
    {
        if (CurrentState is not { } state) return false;
        // 文字を入力中でも、アドレス欄・検索欄へ移るキー（Ctrl+L／F4／Ctrl+F／Ctrl+E）は効かせる
        var jumpKey = (ctrl && !alt && !shift && key is VirtualKey.L or VirtualKey.F or VirtualKey.E) || (!ctrl && !alt && key == VirtualKey.F4);
        if (!ignoreFocus && FocusIsInTextBox() && !jumpKey) return false;
        // 設定画面で割り当てた操作キー（動画のシーク・コマ送り、回転・反転）。修飾キーの組み合わせも含めて完全一致のときだけ。予約キーとは重ならない
        if (TryKeyAction(Combo((int)key, ctrl, shift, alt, win))) return true;
        var inList = ignoreFocus || FocusIsIn(FileList);
        // 削除・コピー・切り取りは、選択が見えていれば効かせる。上へ・更新・プレビューのボタンやタブを押すとフォーカスは一覧の外へ移るが、
        // 選択は残るので、一覧にフォーカスがあるときに限ると「Delete が効かないことがある」になる。ツリーを操作中は対象外
        var onSelection = ignoreFocus || !FocusIsIn(FolderTree);
        var isPc = IsVirtualView(state.Path);   // 「PC」・ブックマーク一覧では、コピー・貼り付け・削除のキーは使わない
        var inBookmarks = IsBookmarks(state.Path);
        var selected = FileList.SelectedItems.OfType<FileEntry>().Select(x => x.FullPath).ToList();

        if (alt && !ctrl)
        {
            switch (key)
            {
                case VirtualKey.Left: BackButton_Click(this, new RoutedEventArgs()); return true;
                case VirtualKey.Right: ForwardButton_Click(this, new RoutedEventArgs()); return true;
                case VirtualKey.Up: UpButton_Click(this, new RoutedEventArgs()); return true;
            }
            return false;
        }

        if (ctrl && !alt)
        {
            switch (key)
            {
                case VirtualKey.C when onSelection && !isPc: return ShellVerbOnSelection("copy", selected, refresh: false);
                case VirtualKey.X when onSelection && !isPc: return ShellVerbOnSelection("cut", selected, refresh: false);
                case VirtualKey.V when !isPc: Track(PasteAsync(state.Path)); return true;
                case VirtualKey.Z when !shift: Track(RunHistoryAsync(undo: true)); return true;
                case VirtualKey.Z when shift: Track(RunHistoryAsync(undo: false)); return true;
                case VirtualKey.Y: Track(RunHistoryAsync(undo: false)); return true;
                case VirtualKey.T when !shift: AddFolderTab(HomePath); return true;
                case VirtualKey.W when FolderTabs.SelectedItem is TabViewItem tab: CloseFolderTab(tab); return true;
                case VirtualKey.D when _videoMode && PreviewPane.Visibility == Visibility.Visible:   // Ctrl+D＝ブックマーク
                    PreviewPointerActivity(forced: true);   // 操作パネルを出す
                    return ToggleBookmark();
                case VirtualKey.L: FocusAddressBox(); return true;
                case (VirtualKey)188: _ = ShowSettingsAsync(); return true; // Ctrl+, ＝設定
                case VirtualKey.F:
                case VirtualKey.E: SearchBox.Focus(FocusState.Keyboard); return true;
                case VirtualKey.R: ReloadByUser(); return true;
                case (VirtualKey)187 or VirtualKey.Add: ChangeFontLevel(+1); return true;       // Ctrl+= / Ctrl++
                case (VirtualKey)189 or VirtualKey.Subtract: ChangeFontLevel(-1); return true;  // Ctrl+-
                case VirtualKey.Number0 or VirtualKey.NumberPad0: SetFontLevel(1); return true; // Ctrl+0（中に戻す）
            }
            return false;
        }

        switch (key)
        {
            case VirtualKey.Delete when onSelection && inBookmarks && !ctrl && selected.Count > 0: return RemoveSelectedBookmarks();   // ファイルは消さず、ブックマークだけ外す
            case VirtualKey.Delete when onSelection && !isPc && !ctrl && selected.Count > 0: Track(DeleteAsync(selected)); return true;
            case VirtualKey.Enter when inList && FileList.SelectedItems.Count == 1 && FileList.SelectedItem is FileEntry entry:
                OpenEntry(entry);
                return true;
            case VirtualKey.Space when _videoMode && PreviewPane.Visibility == Visibility.Visible
                && (ignoreFocus || FocusManager.GetFocusedElement(Root.XamlRoot) is not ComboBox):
                TogglePlayback();   // スペース＝動画の一時停止ON/OFF
                PreviewPointerActivity(forced: true);   // 操作パネルを出す
                return true;
            case VirtualKey.Back when !alt: BackButton_Click(this, new RoutedEventArgs()); return true;
            case VirtualKey.F2 when FocusIsIn(FolderTree): return BeginTreeRename(FolderTree.SelectedNode);
            case VirtualKey.F2 when FocusIsIn(GroupTabs): return BeginGroupRename(GroupTabs.SelectedItem as TabViewItem);
            case VirtualKey.F5: ReloadByUser(); return true;
            case VirtualKey.Escape when _searchText.Length > 0: ClearSearch(); return true;
            case VirtualKey.F4: FocusAddressBox(); return true;
        }
        return false;
    }

    private void FocusAddressBox()
    {
        BeginAddressEdit();
    }

    /// <summary>選択中の項目に、シェルの動詞（copy / cut / delete）を実行する。</summary>
    private bool ShellVerbOnSelection(string verb, List<string> paths, bool refresh)
    {
        if (paths.Count == 0) return false;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        using var menu = ShellMenu.ForItems(paths, false);
        if (menu is null) return false;
        menu.InvokeVerb(verb, hwnd);
        if (refresh) _ = RefreshAfterShellAsync();
        return true;
    }

    // ---- テストモード用 ----

    /// <summary>"ctrl+c"、"alt+left"、"delete" のような指定のキーを押したことにする（フォーカスは問わない）。</summary>
    internal bool TestKey(string spec, bool useFocus = false)
    {
        bool ctrl = false, shift = false, alt = false, win = false;
        VirtualKey? key = null;
        foreach (var part in spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl": ctrl = true; break;
                case "shift": shift = true; break;
                case "alt": alt = true; break;
                case "win": win = true; break;
                case "space": key = VirtualKey.Space; break;
                case ",": case "comma": key = (VirtualKey)188; break;
                case ".": case "period": key = (VirtualKey)190; break;
                case "pageup": key = VirtualKey.PageUp; break;
                case "pagedown": key = VirtualKey.PageDown; break;
                case "left": key = VirtualKey.Left; break;
                case "right": key = VirtualKey.Right; break;
                case "up": key = VirtualKey.Up; break;
                case "delete": key = VirtualKey.Delete; break;
                case "enter": key = VirtualKey.Enter; break;
                case "backspace": key = VirtualKey.Back; break;
                case "f2": key = VirtualKey.F2; break;
                case "f4": key = VirtualKey.F4; break;
                case "f5": key = VirtualKey.F5; break;
                case "esc": key = VirtualKey.Escape; break;
                case "=" or "plus": key = (VirtualKey)187; break;
                case "-" or "minus": key = (VirtualKey)189; break;
                case "0": key = VirtualKey.Number0; break;
                case { Length: 1 } c when char.IsAsciiLetter(c[0]): key = (VirtualKey)char.ToUpperInvariant(c[0]); break;
                default: return false;
            }
        }
        if (key is null) return false;
        if (key == VirtualKey.F2) return BeginRenameSelected();
        return HandleShortcut(key.Value, ctrl, shift, alt, ignoreFocus: !useFocus, win: win);
    }
}
