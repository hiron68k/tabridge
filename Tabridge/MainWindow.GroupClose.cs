using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Tabridge;

// 作業グループを閉じる: タブの×は無く、右クリックの「閉じる」だけ。誤って消さないよう確認ダイアログを出す。
public sealed partial class MainWindow
{
    private ContentDialog? _confirmDialog;

    /// <summary>テストモード用。非 null なら、ダイアログを出さずにこの答えにする（出るはずだった文言は TestLastConfirm に残る）。</summary>
    internal bool? TestConfirmAnswer;
    internal string? TestLastConfirm;

    private int GroupFolderTabCount(TabViewItem tab)
        => ReferenceEquals(tab, GroupTabs.SelectedItem) ? FolderTabs.TabItems.Count : (tab.Tag as WorkGroup)?.Tabs.Count ?? 0;

    private async Task CloseGroupWithConfirmAsync(TabViewItem tab)
    {
        if (GroupTabs.TabItems.Count <= 1 || _confirmDialog is not null) return;
        var message = $"作業グループ「{GroupName(tab)}」を閉じます。\nこのグループのフォルダータブ {GroupFolderTabCount(tab)} 個も一緒に閉じられ、元に戻せません。";
        TestLastConfirm = message;

        bool ok;
        if (TestConfirmAnswer is { } answer) ok = answer;
        else
        {
            _confirmDialog = new ContentDialog
            {
                Title = "作業グループを閉じますか？",
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = "閉じる",
                CloseButtonText = "キャンセル",
                DefaultButton = ContentDialogButton.Close, // Enter で誤って閉じないように
                XamlRoot = Content.XamlRoot,
            };
            try { ok = await _confirmDialog.ShowAsync() == ContentDialogResult.Primary; }
            finally { _confirmDialog = null; }
        }
        if (ok && GroupTabs.TabItems.Contains(tab)) CloseGroup(tab);
    }

    // ---- テストモード用 ----

    internal bool TestConfirmOpen => _confirmDialog is not null;
    internal string? TestConfirmText => (_confirmDialog?.Content as TextBlock)?.Text;

    /// <summary>右クリックの「閉じる」と同じ。answer＝yes/no なら確認を省いてその答えに、show なら実際にダイアログを出したまま戻る。</summary>
    internal async Task<object> TestGroupCloseAsync(int index, string answer)
    {
        if (GroupTabs.TabItems.ElementAtOrDefault(index) is not TabViewItem tab) return false;
        TestConfirmAnswer = answer switch { "yes" => true, "no" => false, _ => null };
        var task = CloseGroupWithConfirmAsync(tab);
        if (answer == "show") { await Task.Delay(300); return new { open = TestConfirmOpen, text = TestConfirmText }; }
        await task;
        TestConfirmAnswer = null;
        return new { text = TestLastConfirm, groups = GroupTabs.TabItems.Count };
    }

    internal void TestConfirmDismiss() => _confirmDialog?.Hide();
}
