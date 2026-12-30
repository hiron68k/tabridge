namespace Tabridge.Tests;

public class FileSorterTests
{
    private SortColumn _column = SortColumn.Name;
    private bool _descending;

    private static FileEntry F(string name, long size = 0, int day = 1, bool dir = false) => new()
    {
        Name = name, FullPath = @"C:\t\" + name, IsDirectory = dir, Size = size, Modified = new DateTime(2026, 1, day),
    };

    private List<string> Sorted(params FileEntry[] items)
    {
        var list = items.ToList();
        FileSorter.Sort(list, new(_column, _descending));
        return list.Select(e => e.Name).ToList();
    }

    [Fact]
    public void 名前は自然順で数字の大小に従う()
    {
        Assert.Equal(["1.txt", "2.txt", "10.txt", "File3", "File20"], Sorted(F("10.txt"), F("2.txt"), F("File20"), F("1.txt"), F("File3")));
    }

    [Fact]
    public void 名前順ではフォルダーが先でファイルは大文字小文字を無視する()
    {
        Assert.Equal(["Zdir", "a.txt", "B.txt", "c.txt"], Sorted(F("c.txt"), F("B.txt"), F("a.txt"), F("Zdir", dir: true)));
    }

    [Theory]
    [InlineData(SortColumn.Name)]
    [InlineData(SortColumn.Modified)]
    [InlineData(SortColumn.Type)]
    [InlineData(SortColumn.Size)]
    public void どの列でも降順でもフォルダーは先(SortColumn column)
    {
        _column = column;
        _descending = true;
        var result = Sorted(F("x.txt", 5, 3), F("d", dir: true), F("y.txt", 9, 1));
        Assert.Equal("d", result[0]);
    }

    [Fact]
    public void サイズ順は昇順と降順で逆になる()
    {
        _column = SortColumn.Size;
        Assert.Equal(["s.txt", "m.txt", "l.txt"], Sorted(F("l.txt", 300), F("s.txt", 1), F("m.txt", 20)));
        _descending = true;
        Assert.Equal(["l.txt", "m.txt", "s.txt"], Sorted(F("l.txt", 300), F("s.txt", 1), F("m.txt", 20)));
    }

    [Fact]
    public void 更新日時順()
    {
        _column = SortColumn.Modified;
        Assert.Equal(["old", "new"], Sorted(F("new", day: 20), F("old", day: 2)));
    }

    [Fact]
    public void 同じ値のときは並べる向きに関わらず名前の昇順()
    {
        _column = SortColumn.Size;
        _descending = true;
        Assert.Equal(["a.txt", "b.txt", "c.txt"], Sorted(F("c.txt", 7), F("a.txt", 7), F("b.txt", 7)));
    }

    [Fact]
    public void 種類順は拡張子ごとにまとまる()
    {
        _column = SortColumn.Type;
        Assert.Equal(["a.jpg", "z.jpg", "b.txt"], Sorted(F("b.txt"), F("z.jpg"), F("a.jpg")));
    }

    [Fact]
    public void 検索結果は同じ名前なら場所の順()
    {
        var a = new FileEntry { Name = "x.txt", FullPath = @"C:\b\x.txt", Location = "b" };
        var b = new FileEntry { Name = "x.txt", FullPath = @"C:\a\x.txt", Location = "a" };
        var list = new List<FileEntry> { a, b };
        FileSorter.Sort(list, new(_column, _descending));
        Assert.Equal(["a", "b"], list.Select(e => e.Location));
    }
}
