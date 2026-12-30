namespace Tabridge.Tests;

public class PropertyColumnTests
{
    [Fact]
    public void Catalog_lists_properties_without_the_built_in_columns()
    {
        var names = PropertySystem.All().Select(p => p.Name).ToList();
        Assert.Contains("System.FileOwner", names);
        Assert.DoesNotContain("System.ItemNameDisplay", names);
        Assert.DoesNotContain("System.Size", names);
    }

    [Fact]
    public void Registering_twice_keeps_one_id_that_the_layout_accepts()
    {
        var a = ColumnDefs.Register("System.FileAttributes", "属性");
        var b = ColumnDefs.Register("system.fileattributes", "属性");
        Assert.Same(a, b);
        Assert.True(ColumnDefs.IsExtra(a.Id));
        Assert.False(ColumnDefs.IsMedia(a.Id));
        try
        {
            ColumnLayout.Instance.SetShown([(int)a.Id]);
            Assert.Equal([(int)a.Id], ColumnLayout.Instance.VisibleIds);
        }
        finally { ColumnLayout.Instance.SetShown(null); }
    }

    [Fact]
    public void Sorts_by_the_value_of_a_property_column()
    {
        var id = ColumnDefs.Register("System.FileOwner", "所有者").Id;
        var dir = Directory.CreateTempSubdirectory("fd-prop-");
        try
        {
            var list = new[] { "b.txt", "a.txt" }.Select(n =>
            {
                var path = Path.Combine(dir.FullName, n);
                File.WriteAllText(path, n);
                return new FileEntry { Name = n, FullPath = path };
            }).ToList();
            FileSorter.Sort(list, new SortOrder(id, false));
            Assert.NotEmpty(list[0].CellText(id));
            Assert.Equal(["a.txt", "b.txt"], list.Select(e => e.Name)); // 所有者が同じなら名前順
        }
        finally { dir.Delete(true); }
    }
}
