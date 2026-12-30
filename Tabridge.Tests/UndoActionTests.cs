namespace Tabridge.Tests;

/// <summary>名前の変更・移動の「元に戻す／やり直す」を、実際の一時フォルダーで確かめる（ごみ箱・シェルのダイアログを使うものは対象外）。</summary>
public sealed class UndoActionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fdtests-" + Guid.NewGuid().ToString("N"));
    private readonly string? _oldOverride = AppSettings.PathOverride;

    public UndoActionTests()
    {
        Directory.CreateDirectory(_dir);
        AppSettings.PathOverride = Path.Combine(_dir, "settings.json");   // ブックマークの保存先を本物の %APPDATA% から離す
        BookmarkStore.Reset();
    }

    public void Dispose()
    {
        BookmarkStore.Reset();
        AppSettings.PathOverride = _oldOverride;
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string P(string name) => Path.Combine(_dir, name);
    private string Make(string name, string text = "x") { var p = P(name); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); return p; }

    [Fact]
    public void 名前の変更を元に戻してやり直せる()
    {
        var a = Make("a.txt"); var b = P("b.txt");
        File.Move(a, b);
        var action = new RenameAction(a, b);

        Assert.Null(action.Undo(IntPtr.Zero));
        Assert.True(File.Exists(a)); Assert.False(File.Exists(b));
        Assert.Equal([a], action.Selection);

        Assert.Null(action.Redo(IntPtr.Zero));
        Assert.True(File.Exists(b)); Assert.False(File.Exists(a));
        Assert.Equal([b], action.Selection);
    }

    [Fact]
    public void 元に戻す先に同名があれば失敗して何も壊さない()
    {
        var a = Make("a.txt", "old"); var b = Make("b.txt", "renamed");
        var action = new RenameAction(a, b);   // a → b に変えた、という記録（a には別のファイルが後からできた）

        var error = action.Undo(IntPtr.Zero);

        Assert.NotNull(error);
        Assert.Contains("同じ名前", error);
        Assert.Equal("old", File.ReadAllText(a));
        Assert.Equal("renamed", File.ReadAllText(b));
    }

    [Fact]
    public void 大文字小文字だけの名前変更も元に戻せる()
    {
        var lower = Make("file.txt"); var upper = P("FILE.TXT");
        File.Move(lower, upper);
        var action = new RenameAction(lower, upper);
        Assert.Null(action.Undo(IntPtr.Zero));
        Assert.Contains("file.txt", Directory.GetFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void 存在しないものを戻そうとするとエラーを返す()
    {
        var action = new RenameAction(P("a.txt"), P("b.txt"));
        Assert.Contains("見つかりません", action.Undo(IntPtr.Zero));
    }

    [Fact]
    public void 複数の移動を元に戻してやり直せる()
    {
        var s1 = Make("src/a.txt"); var s2 = Make("src/b.txt");
        Directory.CreateDirectory(P("dst"));
        var d1 = P(@"dst\a.txt"); var d2 = P(@"dst\b.txt");
        File.Move(s1, d1); File.Move(s2, d2);
        var action = new MoveAction([(s1, d1), (s2, d2)]);

        Assert.Equal("2 個の項目の移動", action.Label);
        Assert.Null(action.Undo(IntPtr.Zero));
        Assert.True(File.Exists(s1) && File.Exists(s2));
        Assert.False(File.Exists(d1) || File.Exists(d2));

        Assert.Null(action.Redo(IntPtr.Zero));
        Assert.True(File.Exists(d1) && File.Exists(d2));
        Assert.Equal([d1, d2], action.Selection);
    }

    [Fact]
    public void 移動の一部だけ失敗したら成功分は戻しエラーをまとめて返す()
    {
        var s1 = Make("src/a.txt"); var s2 = Make("src/b.txt");
        Directory.CreateDirectory(P("dst"));
        var d1 = P(@"dst\a.txt"); var d2 = P(@"dst\b.txt");
        File.Move(s1, d1);   // b は移動した記録だけがあり、実体が無い
        var action = new MoveAction([(s1, d1), (s2, d2)]);
        File.Delete(s2); File.WriteAllText(s2, "again");   // s2 は元の場所にある（dst に無い）

        var error = action.Undo(IntPtr.Zero);

        Assert.NotNull(error);
        Assert.True(File.Exists(s1));
        Assert.Equal([s1], action.Selection);
    }

    [Fact]
    public void フォルダーの移動を元に戻せる()
    {
        Make("src/dir/inner.txt");
        Directory.CreateDirectory(P("dst"));
        Directory.Move(P(@"src\dir"), P(@"dst\dir"));
        var action = new MoveAction([(P(@"src\dir"), P(@"dst\dir"))]);

        Assert.Null(action.Undo(IntPtr.Zero));
        Assert.True(File.Exists(P(@"src\dir\inner.txt")));
    }

    [Fact]
    public void 移動と名前変更でブックマークが追従する()
    {
        var a = Make("video.webm"); var b = P("renamed.webm");
        BookmarkStore.Toggle(a, 12, 100);
        File.Move(a, b);

        Assert.Equal(1, BookmarkStore.Moved(a, b));
        Assert.True(BookmarkStore.Contains(b));
        Assert.False(BookmarkStore.Contains(a));
        Assert.Equal(12, BookmarkStore.Get(b)!.Position);
    }

    [Fact]
    public void フォルダーごとの移動ではその下のブックマークも付け替わる()
    {
        BookmarkStore.Toggle(P(@"old\sub\v.webm"));
        Assert.Equal(1, BookmarkStore.Moved(P("old"), P("new")));
        Assert.True(BookmarkStore.Contains(P(@"new\sub\v.webm")));
        Assert.Equal(0, BookmarkStore.Moved(P("olderthing"), P("x")));   // 名前の前方一致は別物
    }

    [Fact]
    public void ブックマークは保存して読み直せる()
    {
        var v = Make("v.webm");
        Assert.True(BookmarkStore.Toggle(v, 5, 50));
        BookmarkStore.Reset();   // メモリを捨ててファイルから読み直す
        Assert.Equal(5, BookmarkStore.Get(v)!.Position);
        Assert.False(BookmarkStore.Toggle(v));
        BookmarkStore.Reset();
        Assert.False(BookmarkStore.Contains(v));
    }

    [Fact]
    public void 消えたファイルのブックマークは外れ_ドライブごと無いものは残る()
    {
        var alive = Make("alive.webm");
        BookmarkStore.Toggle(alive);
        BookmarkStore.Toggle(P("gone.webm"));
        var absentDrive = Enumerable.Range('Z', 1).Select(c => $"{(char)c}:\\x.webm").First();
        if (Directory.Exists(@"Z:\")) return;   // Z: が実在する環境では、この確認は意味がない
        BookmarkStore.Toggle(absentDrive);

        Assert.Equal(1, BookmarkStore.PruneMissing());
        Assert.True(BookmarkStore.Contains(alive));
        Assert.False(BookmarkStore.Contains(P("gone.webm")));
        Assert.True(BookmarkStore.Contains(absentDrive));
    }
}
