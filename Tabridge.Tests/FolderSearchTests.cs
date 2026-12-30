using System.Collections.Concurrent;
using Xunit;

namespace Tabridge.Tests;

public sealed class FolderSearchTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fdsearch").FullName;

    public FolderSearchTests()
    {
        for (var i = 0; i < 20; i++)
        {
            var dir = Directory.CreateDirectory(Path.Combine(_root, $"d{i}", "深い")).FullName;
            File.WriteAllText(Path.Combine(dir, $"Memo{i}.txt"), "abc");
            File.WriteAllText(Path.Combine(dir, "other.bin"), "");
        }
        var hidden = Directory.CreateDirectory(Path.Combine(_root, "hidden"));
        File.WriteAllText(Path.Combine(hidden.FullName, "memo-in-hidden.txt"), "");
        hidden.Attributes |= FileAttributes.Hidden;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private List<FileEntry> Find(string text, int degree = 8, int max = int.MaxValue)
    {
        var found = new ConcurrentQueue<FileEntry>();
        FolderSearch.Run(_root, text, degree, e => { found.Enqueue(e); return found.Count < max; }, CancellationToken.None);
        return [.. found.OrderBy(e => e.FullPath, StringComparer.Ordinal)];
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    public void FindsInSubfoldersIgnoringCaseAndSkippingHidden(int degree)
    {
        var found = Find("memo", degree);
        Assert.Equal(20, found.Count);
        var first = found.Single(e => e.Name == "Memo0.txt");
        Assert.Equal(Path.Combine("d0", "深い"), first.Location);
        Assert.Equal(3, first.Size);
        Assert.Equal(File.GetLastWriteTime(first.FullPath), first.Modified);
        Assert.False(first.IsDirectory);
    }

    [Fact]
    public void FindsFoldersAndUsesWildcards()
    {
        Assert.Equal(20, Find("深い").Count(e => e.IsDirectory));
        Assert.Equal("", Find("d19").Single().Location);
        Assert.Equal(11, Find("memo1?.txt").Count); // Windows の「?」は0文字にも当たる（memo1.txt と memo10～19）
    }

    [Fact]
    public void StopsWhenTheCallbackSaysSo() => Assert.InRange(Find("memo", degree: 1, max: 3).Count, 3, 3);

    [Fact]
    public void CancelledSearchThrows()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => FolderSearch.Run(_root, "memo", 8, _ => true, cts.Token));
    }

    [Fact]
    public void MissingRootThrows()
        => Assert.ThrowsAny<IOException>(() => FolderSearch.Run(Path.Combine(_root, "none"), "memo", 8, _ => true, CancellationToken.None));
}
