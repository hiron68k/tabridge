using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Tabridge;

// 「PC」ビュー: エクスプローラーの「PC」と同じく、ドライブをタイルで並べる。
// フォルダータブのパスが "PC" のとき、ファイル一覧の代わりに出す（ツリーにも「PC」のルートがある）。
public sealed partial class MainWindow
{
    /// <summary>「PC」を表す仮想のパス。</summary>
    internal const string PcPath = "PC";

    internal static bool IsPc(string? path) => string.Equals(path, PcPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>ひとつ上の階層。ドライブ直下の上は「PC」、「PC」の上はなし。</summary>
    internal static string? ParentOf(string path)
    {
        if (IsPc(path) || IsBookmarks(path)) return null;
        var parent = Directory.GetParent(path)?.FullName;
        return parent ?? (Path.GetPathRoot(path) is { Length: > 0 } ? PcPath : null);
    }

    private int _pcGeneration;
    private readonly ObservableCollection<DriveEntry> _pcDevices = [];
    private readonly ObservableCollection<DriveEntry> _pcNetwork = [];
    private readonly Dictionary<char, string> _testRemembered = []; // テストモード用の「覚えている接続」

    private sealed record DriveRaw(string Root, string Name, DriveType Type, bool Ready, long Total, long Free, string Note = "");

    /// <summary>
    /// ドライブの一覧を読む。ネットワークドライブはサーバーに問い合わせない（切れていると長く止まるため、
    /// 名前と容量は後で1台ずつ読む）。覚えているのに未接続のドライブも入れる。
    /// </summary>
    private static List<DriveRaw> ReadDrives(IReadOnlyDictionary<char, string> extra)
    {
        var list = new List<DriveRaw>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            var letter = char.ToUpperInvariant(drive.Name[0]);
            list.Add(drive.DriveType == DriveType.Network
                ? new DriveRaw(drive.Name, PcItems.NetworkName(letter, PcItems.RemoteOf(letter)), DriveType.Network, false, 0, 0, "接続を確認しています…")
                : ReadDrive(drive));
        }
        var remembered = PcItems.Remembered();
        foreach (var (letter, remote) in extra) remembered[letter] = remote;
        foreach (var (letter, remote) in remembered)
            if (!list.Any(d => char.ToUpperInvariant(d.Root[0]) == letter))
                list.Add(new DriveRaw(letter + @":\", PcItems.NetworkName(letter, remote), DriveType.Network, false, 0, 0, Disconnected));
        return list.OrderBy(d => d.Root, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private const string Disconnected = "切断されています";

    private static DriveRaw ReadDrive(DriveInfo drive)
    {
        var root = drive.Name;
        var name = IconService.DisplayName(root) ?? root;
        bool ready = false;
        long total = 0, free = 0;
        try
        {
            ready = drive.IsReady;
            if (ready) { total = drive.TotalSize; free = drive.TotalFreeSpace; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 容量が取れないドライブ（ロック中など）は、バーなしで出す
        }
        return new DriveRaw(root, name, drive.DriveType, ready, total, free,
            !ready && drive.DriveType == DriveType.Network ? "接続できません" : "");
    }

    private static DriveEntry ToEntry(DriveRaw d)
    {
        var hasBar = d.Ready && d.Total > 0;
        var freeRatio = hasBar ? (double)d.Free / d.Total : 1;
        return new DriveEntry
        {
            Name = d.Name,
            Path = d.Root,
            IsReady = d.Ready,
            IsDisconnected = d.Note == Disconnected,
            HasBar = hasBar,
            UsedPercent = hasBar ? (1 - freeRatio) * 100 : 0,
            Critical = hasBar && freeRatio < 0.10,
            FreeText = hasBar ? $"空き領域 {DriveEntry.FormatCapacity(d.Free)}/{DriveEntry.FormatCapacity(d.Total)}" : d.Note,
        };
    }

    /// <summary>「PC」ビューの中身（ドライブ・機器のタイル）を作る。</summary>
    private async Task ShowPcAsync()
    {
        var generation = ++_pcGeneration;
        var extra = new Dictionary<char, string>(_testRemembered);
        var raws = await Task.Run(() => ReadDrives(extra));
        if (!IsCurrentPc(generation)) return;

        _pcDevices.Clear();
        _pcNetwork.Clear();
        foreach (var raw in raws)
            (raw.Type == DriveType.Network ? _pcNetwork : _pcDevices).Add(ToEntry(raw));
        UpdatePcCounts();
        foreach (var entry in _pcDevices.Concat(_pcNetwork).ToList())
            _ = LoadDriveIconAsync(entry, generation);

        foreach (var raw in raws.Where(d => d.Type == DriveType.Network && d.Note != Disconnected))
            _ = LoadNetworkDriveAsync(raw.Root, generation);
        _ = LoadShellEntriesAsync(generation);
    }

    private bool IsCurrentPc(int generation)
        => generation == _pcGeneration && CurrentState is { } state && IsPc(state.Path);

    private void UpdatePcCounts()
    {
        PcNetworkHeader.Visibility = PcNetwork.Visibility = _pcNetwork.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = $"{_pcDevices.Count + _pcNetwork.Count} 個の項目";
    }

    // ネットワークドライブの名前と容量を読んで、タイルを差し替える
    private async Task LoadNetworkDriveAsync(string root, int generation)
    {
        var raw = await Task.Run(() => ReadDrive(new DriveInfo(root)));
        if (!IsCurrentPc(generation)) return;
        var index = _pcNetwork.ToList().FindIndex(d => d.Path == root);
        if (index < 0) return;
        var entry = ToEntry(raw);
        entry.Icon = _pcNetwork[index].Icon;
        _pcNetwork[index] = entry;
        _ = LoadDriveIconAsync(entry, generation);
    }

    // 機器（メディア サーバー・スマートフォン等）とネットワークの場所を足す
    private async Task LoadShellEntriesAsync(int generation)
    {
        var found = await PcItems.ReadShellEntriesAsync();
        if (!IsCurrentPc(generation)) return;
        foreach (var item in found)
        {
            var entry = new DriveEntry { Name = item.Name, Path = item.ParsingName, IsReady = true, IsShellItem = true };
            (item.Network ? _pcNetwork : _pcDevices).Add(entry);
            _ = LoadDriveIconAsync(entry, generation);
        }
        UpdatePcCounts();
    }

    private async Task LoadDriveIconAsync(DriveEntry entry, int generation)
    {
        var icon = entry.IsShellItem ? IconService.GetShellItemIcon(entry.Path)
            : entry.IsDisconnected ? null
            : await IconService.GetDriveIconAsync(entry.Path);
        if (generation == _pcGeneration && icon is not null) entry.Icon = icon;
    }

    private void InitPc()
    {
        PcNetwork.ItemTemplate = PcDrives.ItemTemplate;
        PcDrives.ItemsSource = _pcDevices;
        PcNetwork.ItemsSource = _pcNetwork;
    }

    /// <summary>
    /// タイルを開く。機器はエクスプローラーと同じ既定の操作、切断中のネットワークドライブはつなぎ直してから開く。
    /// 準備ができていなければ何もしない。
    /// </summary>
    internal void OpenDrive(DriveEntry entry)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (entry.IsShellItem)
        {
            if (!PcItems.Open(hwnd, entry.Path)) StatusText.Text = $"{entry.Name} を開けません";
            return;
        }
        if (entry.IsDisconnected)
        {
            Track(ReconnectAsync(entry, hwnd));
            return;
        }
        if (!entry.IsReady)
        {
            StatusText.Text = $"{entry.Name} は準備ができていません";
            return;
        }
        Navigate(entry.Path);
    }

    private async Task ReconnectAsync(DriveEntry entry, nint hwnd)
    {
        var tab = CurrentState;
        StatusText.Text = $"{entry.Name} に接続しています…";
        var ok = await Task.Run(() => PcItems.Restore(hwnd, entry.Path[0]) && Directory.Exists(entry.Path));
        if (CurrentState != tab || tab is null || !IsPc(tab.Path)) return; // 待っている間に移動した
        if (ok) Navigate(entry.Path);
        else StatusText.Text = $"{entry.Name} に接続できません";
    }

    private DriveEntry? DriveAt(Windows.Foundation.Point position)
    {
        foreach (var element in VisualTreeHelper.FindElementsInHostCoordinates(position, Root))
            for (DependencyObject? o = element; o is not null; o = VisualTreeHelper.GetParent(o))
                if (o is GridViewItem { Content: DriveEntry entry })
                    return entry;
        return null;
    }

    private void PcDrives_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (DriveAt(e.GetPosition(Root)) is { } entry) OpenDrive(entry);
    }

    private void PcDrives_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (DriveAt(e.GetPosition(Root)) is not { } entry || CurrentState is null) return;
        e.Handled = true;
        ((GridView)sender).SelectedItem = entry;
        var extended = IsShiftDown();
        DispatcherQueue.TryEnqueue(() => _ = ShowShellMenuAsync([entry.Path], CurrentState.Path, extended));
    }

    // ---- テストモード用 ----

    internal object TestPcSnapshot() => new
    {
        visible = PcView.Visibility == Visibility.Visible,
        devices = _pcDevices.Select(Describe).ToList(),
        network = _pcNetwork.Select(Describe).ToList(),
    };

    private static object Describe(DriveEntry d)
        => new { name = d.Name, path = d.Path, ready = d.IsReady, bar = d.HasBar, critical = d.Critical, free = d.FreeText, disconnected = d.IsDisconnected, shellItem = d.IsShellItem, hasIcon = d.Icon is not null };

    /// <summary>テスト用: 「覚えている接続」を足す（レジストリは触らない）。</summary>
    internal void TestPcRemember(string letter, string remote) => _testRemembered[char.ToUpperInvariant(letter[0])] = remote;

    internal bool TestPcOpen(string path)
    {
        var entry = _pcDevices.Concat(_pcNetwork)
            .FirstOrDefault(d => string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return false;
        OpenDrive(entry);
        return true;
    }
}
