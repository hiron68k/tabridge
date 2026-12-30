namespace Tabridge.Tests;

// ブックマークが、アプリの外で移動・名前変更された動画をファイル ID で追いかけること（一時フォルダーが NTFS であること前提）。
public sealed class BookmarkTrackingTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fdbm").FullName;
    private readonly string? _oldPath = AppSettings.PathOverride;

    public BookmarkTrackingTests()
    {
        AppSettings.PathOverride = P("settings.json");
        BookmarkStore.Reset();
    }

    public void Dispose()
    {
        BookmarkStore.Reset();
        AppSettings.PathOverride = _oldPath;
        Directory.Delete(_dir, recursive: true);
    }

    private string P(string name) => Path.Combine(_dir, name);
    private string Make(string name) { File.WriteAllText(P(name), name); return P(name); }

    [Fact]
    public void FollowsMoveAndRenameDoneOutsideTheApp()
    {
        var file = Make("a.webm");
        BookmarkStore.Toggle(file, position: 12);
        Directory.CreateDirectory(P("sub"));
        File.Move(file, P(@"sub\b.webm"));

        Assert.Equal(0, BookmarkStore.PruneMissing(out var found));
        Assert.Equal(1, found);
        Assert.Equal(12, BookmarkStore.Get(P(@"sub\b.webm"))!.Position);
    }

    [Fact]
    public void FollowsAfterReload()
    {
        var file = Make("a.webm");
        BookmarkStore.Toggle(file);
        BookmarkStore.Reset();   // 保存した ID を読み直す
        File.Move(file, P("b.webm"));

        BookmarkStore.PruneMissing();
        Assert.True(BookmarkStore.Contains(P("b.webm")));
    }

    [Fact]
    public void OpeningTheMovedVideoRelinksIt()
    {
        var file = Make("a.webm");
        BookmarkStore.Toggle(file);
        File.Move(file, P("b.webm"));

        Assert.True(BookmarkStore.Relink(P("b.webm")));
        Assert.True(BookmarkStore.Contains(P("b.webm")));
        Assert.False(BookmarkStore.Contains(file));
    }

    [Fact]
    public void DeletedFileIsRemovedEvenIfSameNameExistsElsewhere()
    {
        var file = Make("a.webm");
        BookmarkStore.Toggle(file);
        Directory.CreateDirectory(P("sub"));
        Make(@"sub\a.webm");
        File.Delete(file);

        Assert.Equal(1, BookmarkStore.PruneMissing());
        Assert.Empty(BookmarkStore.Snapshot());
    }
}
