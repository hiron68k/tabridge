using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;

namespace Tabridge;

/// <summary>
/// 一覧の1行の、名前以外の列（表示する列ごとの TextBlock）。<see cref="ColumnLayout"/> の並び・幅・表示に追従し、
/// メディアの列があれば、その行のプロパティを裏で読み込んで（<see cref="MediaLoader"/>）読めた時点で表示を更新する。
/// </summary>
public sealed class RowCells : Grid
{
    private FileEntry? _entry;
    private int _structure = -1;
    private readonly Dictionary<int, TextBlock> _cells = new();
    private bool _attached;

    public RowCells()
    {
        ColumnSpacing = 8;
        VerticalAlignment = VerticalAlignment.Center;
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    /// <summary>この行の FileEntry（x:Bind の型生成で FileEntry を作ろうとして失敗しないよう、型は object）。</summary>
    public object? Entry
    {
        get => _entry;
        set
        {
            if (ReferenceEquals(_entry, value)) return;
            Detach();
            _entry = value as FileEntry;
            if (IsLoaded) Attach();
            Refresh();
        }
    }

    private void Attach()
    {
        if (_attached) return;
        _attached = true;
        ColumnLayout.Instance.PropertyChanged += OnLayout;
        if (_entry is not null) _entry.PropertyChanged += OnEntry;
        Refresh();
    }

    private void Detach()
    {
        if (!_attached) return;
        _attached = false;
        ColumnLayout.Instance.PropertyChanged -= OnLayout;
        if (_entry is not null) _entry.PropertyChanged -= OnEntry;
    }

    private void OnLayout(object? sender, PropertyChangedEventArgs e) => Refresh();

    private void OnEntry(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "Cells" or nameof(FileEntry.SizeText) or nameof(FileEntry.MetaText)) UpdateTexts();
    }

    private void Refresh()
    {
        var layout = ColumnLayout.Instance;
        var ids = layout.VisibleIds;
        if (_structure != layout.Structure || ColumnDefinitions.Count != ids.Length)
        {
            _structure = layout.Structure;
            ColumnDefinitions.Clear();
            Children.Clear();
            for (var i = 0; i < ids.Length; i++)
            {
                ColumnDefinitions.Add(new ColumnDefinition());
                var cell = CellFor(ids[i]);
                SetColumn(cell, i);
                Children.Add(cell);
            }
        }
        for (var i = 0; i < ids.Length; i++) ColumnDefinitions[i].Width = new GridLength(layout.WidthOf(ids[i]));
        UpdateTexts();
        if (_entry is { MediaLoaded: false } e && ids.Any(i => ColumnDefs.IsMedia((SortColumn)i))) MediaLoader.Request(e, DispatcherQueue);
        if (_entry is { } entry && ids.Any(i => ColumnDefs.IsExtra((SortColumn)i))
            && entry.TakeUnreadProps(ids.Where(i => ColumnDefs.IsExtra((SortColumn)i))) is { Length: > 0 } unread)
            MediaLoader.RequestProps(entry, unread, DispatcherQueue);
    }

    private void UpdateTexts()
    {
        foreach (var (id, tb) in _cells)
            tb.Text = _entry?.CellText((SortColumn)id) ?? "";
    }

    private TextBlock CellFor(int id)
    {
        if (_cells.TryGetValue(id, out var tb)) return tb;
        tb = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (ColumnDefs.Get(id).RightAligned) { tb.TextAlignment = TextAlignment.Right; tb.HorizontalAlignment = HorizontalAlignment.Stretch; }
        if (AppFont.Current is { } font)
            tb.SetBinding(TextBlock.FontSizeProperty, new Binding { Source = font, Path = new PropertyPath("Size") });
        return _cells[id] = tb;
    }
}

/// <summary>メディアのプロパティを裏で読む（同時に3つまで）。読めたら UI スレッドで行へ知らせる。</summary>
internal static class MediaLoader
{
    private static readonly SemaphoreSlim Gate = new(3);

    public static void Request(FileEntry entry, DispatcherQueue ui)
    {
        if (entry.MediaRequested || entry.MediaLoaded) return;
        entry.MediaRequested = true;
        Run(entry, entry.LoadMedia, ui);
    }

    public static void RequestProps(FileEntry entry, int[] ids, DispatcherQueue ui) => Run(entry, () => entry.LoadProps(ids), ui);

    private static void Run(FileEntry entry, Action load, DispatcherQueue ui)
    {
        _ = Task.Run(async () =>
        {
            await Gate.WaitAsync();
            try { load(); }
            catch { /* 読めなければ空欄のまま */ }
            finally { Gate.Release(); }
            ui.TryEnqueue(entry.NotifyCells);
        });
    }
}
