namespace Tabridge.Tests;

public class PathTests
{
    [Theory]
    [InlineData(@"C:\Windows", @"C:\Windows")]
    [InlineData(@"""C:\Windows""", @"C:\Windows")]
    [InlineData("  C:\\Windows  ", @"C:\Windows")]
    [InlineData(@"c:\windows\", @"c:\windows")]
    [InlineData("C:/Windows/System32/", @"C:\Windows\System32")]
    [InlineData(@"C:\Windows\System32\..", @"C:\Windows")]
    [InlineData(@"C:\", @"C:\")]
    [InlineData("c:", @"c:\")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    public void CleanPath_は入力を整える(string input, string expected)
        => Assert.Equal(expected, MainWindow.CleanPath(input));

    [Fact]
    public void CleanPath_は環境変数を展開する()
        => Assert.Equal(Environment.GetEnvironmentVariable("USERPROFILE") + @"\Downloads", MainWindow.CleanPath(@"%USERPROFILE%\Downloads"));

    [Fact]
    public void CleanPath_は長すぎるパスで_null()
        => Assert.Null(MainWindow.CleanPath(@"C:\" + new string('a', 40000)));   // | や ? は .NET が通すので、後段の「見つかりません」で弾かれる

    [Fact]
    public void FixCase_は実際の大文字小文字に直す()
        => Assert.Equal(@"C:\Windows", MainWindow.FixCase(@"c:\windows"));

    [Fact]
    public void FixCase_は存在しない部分をそのまま残す()
        => Assert.Equal(@"C:\Windows\no_such_dir_xyz", MainWindow.FixCase(@"c:\windows\no_such_dir_xyz"));

    [Fact]
    public void DescribeOpenError_は日本語の理由を返す()
    {
        Assert.Contains("アクセスが拒否されました", MainWindow.DescribeOpenError(new UnauthorizedAccessException(), @"C:\x"));
        Assert.Contains("見つかりません", MainWindow.DescribeOpenError(new DirectoryNotFoundException(), @"C:\x"));
        Assert.Contains("長すぎます", MainWindow.DescribeOpenError(new PathTooLongException(), @"C:\x"));
    }

    [Theory]
    [InlineData(@"C:\a\f.txt", @"C:\b", true, true)]
    [InlineData(@"C:\a\f.txt", @"C:\a", true, false)]    // 同じフォルダーへの移動は何も起きない
    [InlineData(@"C:\a\f.txt", @"C:\a", false, true)]    // 同じフォルダーへのコピーは「名前 - コピー」ができる
    [InlineData(@"C:\a", @"C:\a", false, false)]         // 自分自身へ
    [InlineData(@"C:\a", @"C:\a\sub", true, false)]      // 自分の中へ
    [InlineData(@"C:\a", @"C:\a\sub", false, false)]
    [InlineData(@"C:\ab", @"C:\a", true, true)]          // 名前の前方一致は別物
    public void IsMeaningful_はコピー移動の意味を判定する(string src, string dest, bool move, bool expected)
        => Assert.Equal(expected, FileOperations.IsMeaningful(src, dest, move));

    [Fact]
    public void SameRoot_はドライブの一致を見る()
    {
        Assert.True(FileOperations.SameRoot(@"C:\a", @"c:\b\c"));
        Assert.False(FileOperations.SameRoot(@"C:\a", @"D:\a"));
    }

    [Theory]
    [InlineData(@"C:\a\b\c", @"C:\a", @"C:\a\b")]
    [InlineData(@"C:\a\b", @"C:\a", @"C:\a\b")]
    [InlineData(@"C:\a\b", @"C:\", @"C:\a")]
    [InlineData(@"c:\A\B", @"C:\a\", @"C:\a\B")]
    [InlineData(@"C:\a", @"C:\a", null)]
    [InlineData(@"C:\ab\c", @"C:\a", null)]
    [InlineData(@"C:\a", @"C:\a\b", null)]
    [InlineData("PC", @"C:\", null)]
    public void ChildToReveal_は戻り先の直下の子を返す(string from, string to, string? expected)
        => Assert.Equal(expected, MainWindow.ChildToReveal(from, to));
}
