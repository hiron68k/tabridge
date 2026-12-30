using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Tabridge;

// 一覧で文字を打つと、その文字で始まる項目を選ぶ（エクスプローラーと同じ）。
//   続けて打つと「先頭の数文字」で探し、約1秒空くと打ち直し。同じ文字の連打は、その文字で始まる項目を順に移る。
public sealed partial class MainWindow
{
    private static readonly TimeSpan TypeAheadTimeout = TimeSpan.FromSeconds(1);

    private string _typed = "";
    private long _typedAt;
    private bool _keyWasShortcut;   // 直前のキーがショートカット（回転キーなど）として使われた。その文字では選ばない

    private void InitTypeAhead()
    {
        Root.CharacterReceived += Root_CharacterReceived;
    }

    private void Root_CharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (_keyWasShortcut || IsDown(Windows.System.VirtualKey.Control) || IsDown(Windows.System.VirtualKey.Menu)) return;
        // 文字の入力欄・選択ボックス・フォルダーツリーにフォーカスがあるときは、そちらの操作
        if (_editing is not null || FocusIsInTextBox() || FocusIsIn(FolderTree)
            || FocusManager.GetFocusedElement(Root.XamlRoot) is ComboBox or ComboBoxItem) return;
        if (TypeAhead(e.Character)) e.Handled = true;
    }

    /// <summary>1文字打ったものとして、合う項目を選ぶ。選べたら true。</summary>
    private bool TypeAhead(char c)
    {
        if (char.IsControl(c)) return false;
        if (FileList.Visibility != Visibility.Visible || FileList.ItemsSource is not IReadOnlyList<FileEntry> items || items.Count == 0) return false;

        var now = Environment.TickCount64;
        if (now - _typedAt > TypeAheadTimeout.TotalMilliseconds) _typed = "";
        if (c == ' ' && _typed.Length == 0) return false;   // 最初のスペースは、選択の切り替えや一時停止のもの
        _typed += c;
        _typedAt = now;

        // 同じ文字の連打は「その文字の次の項目」。それ以外は、打った文字で始まる項目（今の項目が合うなら動かない）
        var repeated = _typed.All(x => char.ToUpperInvariant(x) == char.ToUpperInvariant(_typed[0]));
        var prefix = repeated ? _typed[..1] : _typed;

        var current = -1;
        if (FileList.SelectedItem is FileEntry selected)
            for (var i = 0; i < items.Count && current < 0; i++)
                if (ReferenceEquals(items[i], selected)) current = i;
        var start = current < 0 ? 0 : repeated ? current + 1 : current;

        var compare = CultureInfo.CurrentCulture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;
        for (var n = 0; n < items.Count; n++)
        {
            var entry = items[(start + n) % items.Count];
            if (!compare.IsPrefix(entry.Name, prefix, options)) continue;
            SelectByTyping(entry);
            return true;
        }
        return false;
    }

    private void SelectByTyping(FileEntry entry)
    {
        if (FileList.SelectedItems.Count != 1 || !ReferenceEquals(FileList.SelectedItem, entry))
        {
            FileList.SelectedItems.Clear();
            FileList.SelectedItems.Add(entry);
        }
        FileList.ScrollIntoView(entry);
        // 続けて矢印キーや Enter が使えるよう、フォーカスも移す
        FileList.UpdateLayout();
        (FileList.ContainerFromItem(entry) as ListViewItem)?.Focus(FocusState.Keyboard);
    }

    // ---- テストモード用 ----

    internal bool TestType(string text)
    {
        var hit = false;
        foreach (var c in text) hit = TypeAhead(c);
        return hit;
    }
}
