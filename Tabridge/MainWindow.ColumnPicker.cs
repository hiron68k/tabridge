using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Tabridge;

// 列の「その他…」: プロパティシステムの項目を検索して選ぶ。選んだ項目は ColumnDefs に登録し（設定に名前で保存）、
// 以後はふつうの列と同じに扱う（右クリックのメニュー・並べ替え・入れ替え・幅・タブごと）。
public sealed partial class MainWindow
{
    private sealed class PropertyItem(string name, string title, string label)
    {
        public string Name => name;
        public string Title => title;
        public override string ToString() => label;
    }

    private ContentDialog? _columnDialog;
    private TextBox? _columnFilter;
    private ListView? _columnList;
    private List<PropertyItem> _columnItems = new();
    private readonly HashSet<string> _columnChecked = new(StringComparer.OrdinalIgnoreCase);
    private bool _columnRefilling;
    private bool _columnDialogBusy;

    /// <summary>設定に保存してある「その他」の列を登録する（列の見出しとタブの復元より先に呼ぶ）。</summary>
    private void InitExtraColumns()
    {
        foreach (var name in _settings.ExtraColumns) ColumnDefs.Register(name, PropertySystem.Title(name) ?? name);
    }

    private async Task ShowColumnPickerAsync()
    {
        if (_columnDialogBusy || CurrentState is not { } state) return;
        _columnDialogBusy = true;
        try
        {
            var all = await Task.Run(PropertySystem.All);
            var repeated = all.GroupBy(p => p.Title).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
            _columnChecked.Clear();
            foreach (var def in ColumnDefs.Extras)
                if (state.ShownColumns.Contains((int)def.Id)) _columnChecked.Add(def.Property!);
            // 開いたとき、表示中のものを上に出す。同じ表示名が複数あるものは正式名を添える
            _columnItems = all.OrderBy(p => _columnChecked.Contains(p.Name) ? 0 : 1)
                .Select(p => new PropertyItem(p.Name, p.Title, repeated.Contains(p.Title) ? $"{p.Title}（{p.Name}）" : p.Title))
                .ToList();

            _columnFilter = new TextBox { PlaceholderText = "項目を検索" };
            _columnList = new ListView
            {
                SelectionMode = ListViewSelectionMode.Multiple,
                Height = Math.Clamp(Root.ActualHeight - 300, 120, 460),
                Width = 420,
            };
            _columnFilter.TextChanged += (_, _) => FillColumnList();
            _columnList.SelectionChanged += (_, e) =>
            {
                if (_columnRefilling) return;
                foreach (var i in e.AddedItems.OfType<PropertyItem>()) _columnChecked.Add(i.Name);
                foreach (var i in e.RemovedItems.OfType<PropertyItem>()) _columnChecked.Remove(i.Name);
            };
            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(_columnFilter);
            panel.Children.Add(_columnList);
            _columnDialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.ActualTheme,
                Title = "列の選択",
                Content = panel,
                PrimaryButtonText = "OK",
                CloseButtonText = "キャンセル",
                DefaultButton = ContentDialogButton.Primary,
            };
            FillColumnList();
            if (await _columnDialog.ShowAsync() == ContentDialogResult.Primary && CurrentState == state) ApplyPropertyColumns(_columnChecked);
        }
        finally
        {
            _columnDialog = null;
            _columnList = null;
            _columnFilter = null;
            _columnDialogBusy = false;
        }
    }

    private void FillColumnList()
    {
        if (_columnList is null || _columnFilter is null) return;
        var text = _columnFilter.Text.Trim();
        var shown = _columnItems.Where(i => text.Length == 0
            || i.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase)
            || i.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        _columnRefilling = true;
        _columnList.ItemsSource = shown;
        foreach (var i in shown.Where(i => _columnChecked.Contains(i.Name))) _columnList.SelectedItems.Add(i);
        _columnRefilling = false;
    }

    /// <summary>今のタブの「その他」の列を、names のとおりにする。新しく足すものは右端に付く。</summary>
    private void ApplyPropertyColumns(IReadOnlyCollection<string> names)
    {
        if (CurrentState is not { } state) return;
        foreach (var def in ColumnDefs.Extras)
            if (state.ShownColumns.Contains((int)def.Id) && !names.Contains(def.Property!, StringComparer.OrdinalIgnoreCase))
                SetColumnVisible((int)def.Id, false);
        var titles = PropertySystem.All().ToDictionary(p => p.Name, p => p.Title, StringComparer.OrdinalIgnoreCase);
        foreach (var name in names.OrderBy(n => titles.GetValueOrDefault(n, n), StringComparer.CurrentCulture))
        {
            var def = RegisterColumn(name, titles.GetValueOrDefault(name, name));
            if (!state.ShownColumns.Contains((int)def.Id)) SetColumnVisible((int)def.Id, true);
        }
    }

    private ColumnDef RegisterColumn(string name, string title)
    {
        var def = ColumnDefs.Register(name, title);
        if (!_headerCells.ContainsKey((int)def.Id)) CreateHeaderCell(def);
        return def;
    }

    // ---- テストモード用 ----

    internal async Task<object> TestPropertyListAsync(string filter)
    {
        var all = await Task.Run(PropertySystem.All);
        var hit = all.Where(p => p.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase) || p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
        return new { total = all.Count, matched = hit.Count, items = hit.Take(30).Select(p => $"{p.Title}|{p.Name}").ToArray() };
    }

    /// <summary>mode: show / filter:文字 / check:正式名 / uncheck:正式名 / ok / cancel / state。</summary>
    internal async Task<object> TestColumnDialogAsync(string mode)
    {
        var (verb, arg) = mode.Split(':', 2) is [var v, var a] ? (v, a) : (mode, "");
        switch (verb)
        {
            case "show":
                _ = ShowColumnPickerAsync();
                for (var i = 0; i < 100 && _columnList is null; i++) await Task.Delay(100);
                break;
            case "filter" when _columnFilter is not null: _columnFilter.Text = arg; break;
            case "check" or "uncheck" when _columnList is not null:
                var item = _columnList.Items.OfType<PropertyItem>().FirstOrDefault(p => p.Name == arg);
                if (item is null) break;
                if (verb == "check") _columnList.SelectedItems.Add(item); else _columnList.SelectedItems.Remove(item);
                break;
            case "ok" when _columnDialog is not null:
                // ボタンは押せないので、OK と同じ反映をしてから閉じる
                var names = _columnChecked.ToList();
                _columnDialog.Hide();
                ApplyPropertyColumns(names);
                break;
            case "cancel": _columnDialog?.Hide(); break;
        }
        await Task.Delay(200);
        return new { open = _columnDialog is not null, listed = _columnList?.Items.Count ?? 0, selected = _columnList?.SelectedItems.Count ?? 0, checkedNames = _columnChecked.ToArray() };
    }
}
