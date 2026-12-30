using System.ComponentModel;
using Microsoft.UI.Xaml;

namespace Tabridge;

/// <summary>
/// ファイル一覧の列幅と、表示する列（その並び順）。ヘッダーと各行で共有し、変更は即座に全体へ反映される。
/// 列の番号（id）は <see cref="SortColumn"/> と同じ。0=名前は常に先頭で動かせない。
/// 表示する列とその並び（<see cref="Shown"/>）はタブごと（切り替え時に <see cref="SetShown"/>。足した列は右端に付く）、幅は全タブ共通。
/// </summary>
public sealed class ColumnLayout : INotifyPropertyChanged
{
    public static ColumnLayout Instance { get; } = new();

    private const double MinWidth = 48;

    private readonly Dictionary<int, double> _width = new();   // 変えていない列は既定の幅
    private List<int> _shown = ColumnDefs.DefaultVisible.ToList();   // 表示中の列 id（左から。名前を除く）

    private ColumnLayout()
    {
        _width[0] = 320;
    }

    /// <summary>列の数や並びが変わるたびに増える（行・ヘッダーが作り直しの要否を判断する）。幅だけの変更では増えない。</summary>
    public int Structure { get; private set; }

    /// <summary>表示中の列 id（左から。名前を除く）。</summary>
    public int[] VisibleIds => [.. _shown];

    /// <summary>表示中の列の幅の合計（名前を含む。ファイル一覧の中身の幅）。</summary>
    public double Total => _width[0] + _shown.Sum(WidthOf);

    /// <summary>名前を除く、表示中の列の数。</summary>
    public int VisibleCount => _shown.Count;

    public bool IsVisible(int id) => id == 0 || _shown.Contains(id);
    public double NameWidthValue => _width[0];
    public GridLength NameWidth => new(_width[0]);
    public double WidthOf(int id) => _width.TryGetValue(id, out var w) ? w : ColumnDefs.Get(id).DefaultWidth;

    /// <summary>列 id の表示中の位置（0=名前、1〜）。非表示は -1。</summary>
    public int SlotOf(int id)
    {
        if (id == 0) return 0;
        var i = _shown.IndexOf(id);
        return i < 0 ? -1 : i + 1;
    }

    /// <summary>表示中の列 id と並び（今のタブの設定。保存用）。</summary>
    public List<int> Shown => _shown.ToList();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>表示する列と並びを設定する（タブの切り替え・メニューの操作）。null＝既定。変わったら true。</summary>
    public bool SetShown(IEnumerable<int>? shown)
    {
        var next = (shown ?? ColumnDefs.DefaultVisible).Where(ColumnDefs.IsKnown).Distinct().ToList();
        if (next.SequenceEqual(_shown)) return false;
        _shown = next;
        Structure++;
        Changed();
        return true;
    }

    public void Resize(int id, double delta)
    {
        var next = Math.Max(MinWidth, WidthOf(id) + delta);
        if (next == WidthOf(id)) return;
        _width[id] = next;
        Changed();
    }

    /// <summary>列 id を、表示中の列の中の位置 toSlot（1〜）へ移す。変わったら true。</summary>
    public bool Move(int id, int toSlot)
    {
        var from = _shown.IndexOf(id);
        if (from < 0) return false;
        toSlot = Math.Clamp(toSlot, 1, _shown.Count);
        if (from == toSlot - 1) return false;
        _shown.RemoveAt(from);
        _shown.Insert(toSlot - 1, id);
        Structure++;
        Changed();
        return true;
    }

    private void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null)); // 全部が変わった扱い
}
