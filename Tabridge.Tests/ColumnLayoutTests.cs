namespace Tabridge.Tests;

public class ColumnLayoutTests
{
    // ColumnLayout は共有のインスタンスなので、各テストの最後に元へ戻す
    private static void Reset() => ColumnLayout.Instance.SetShown(null);

    [Fact]
    public void Default_shows_modified_type_size()
    {
        Reset();
        Assert.Equal([1, 2, 3], ColumnLayout.Instance.VisibleIds);
    }

    [Fact]
    public void Columns_appear_in_the_order_they_were_given()
    {
        var l = ColumnLayout.Instance;
        try
        {
            l.SetShown([(int)SortColumn.Duration, (int)SortColumn.Size, (int)SortColumn.Created]);
            Assert.Equal([7, 3, 4], l.VisibleIds);
            Assert.Equal(1, l.SlotOf(7));
            Assert.Equal(-1, l.SlotOf(1));
            Assert.Equal(l.WidthOf(0) + l.WidthOf(3) + l.WidthOf(4) + l.WidthOf(7), l.Total);
        }
        finally { Reset(); }
    }

    [Fact]
    public void Added_column_goes_to_the_right_end()
    {
        var l = ColumnLayout.Instance;
        try
        {
            var shown = l.Shown;
            shown.Add((int)SortColumn.Dimensions);   // メニューで足したときと同じ（末尾に付ける）
            shown.Add((int)SortColumn.Duration);
            l.SetShown(shown);
            Assert.Equal([1, 2, 3, 6, 7], l.VisibleIds);
        }
        finally { Reset(); }
    }

    [Fact]
    public void Move_reorders_only_shown_columns()
    {
        var l = ColumnLayout.Instance;
        try
        {
            l.SetShown([1, 3, 7]);
            Assert.True(l.Move(7, 1));
            Assert.Equal([7, 1, 3], l.VisibleIds);
            Assert.False(l.Move(7, 1));
            Assert.False(l.Move(2, 1));              // 隠れた列は動かせない
        }
        finally { Reset(); }
    }

    [Fact]
    public void SetShown_reports_change_only_when_different_and_ignores_unknown()
    {
        var l = ColumnLayout.Instance;
        try
        {
            Assert.False(l.SetShown(null));
            Assert.True(l.SetShown([1, 99]));
            Assert.Equal([1], l.VisibleIds);
            Assert.False(l.SetShown([1]));
            Assert.True(l.SetShown([3, 1]));         // 並びだけの違いも変更
        }
        finally { Reset(); }
    }
}

public class DurationTextTests
{
    [Theory]
    [InlineData(0, "00:00:00")]
    [InlineData(30, "00:00:30")]
    [InlineData(43 * 60 + 5, "00:43:05")]
    [InlineData(3600 * 2 + 61, "02:01:01")]
    [InlineData(3600 * 100, "100:00:00")]
    public void Formats_like_explorer(int seconds, string expected)
        => Assert.Equal(expected, FileEntry.DurationText(TimeSpan.FromSeconds(seconds)));
}

public class SizeTextTests
{
    [Theory]
    [InlineData(0, "0")]
    [InlineData(300, "300")]
    [InlineData(1024, "1,024")]
    [InlineData(1671333, "1,671,333")]
    public void Bytes_column_has_no_unit(long bytes, string expected)
        => Assert.Equal(expected, FileEntry.FormatSizeBytes(bytes));

    [Theory]
    [InlineData(28, "28 バイト")]
    [InlineData(1024, "1 KB")]
    [InlineData(1671333, "1.6 MB")]
    public void Size_column_is_explorer_style(long bytes, string expected)
        => Assert.Equal(expected, FileEntry.FormatSize(bytes));
}
