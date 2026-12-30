using Xunit;

namespace Tabridge.Tests;

public class DragFinishTests
{
    [Fact]
    public void アプリ内のドラッグはコピーの前に終わらせる()
        => Assert.True(MainWindow.CanFinishDragFirst(true, [Path.Combine(Path.GetTempPath(), "a.txt")]));

    [Fact]
    public void 他のアプリの普通のファイルはコピーの前に終わらせる()
        => Assert.True(MainWindow.CanFinishDragFirst(false, [@"C:\data\a.txt"]));

    [Fact]
    public void 他のアプリの一時ファイルはコピーが終わるまで待たせる()
        => Assert.False(MainWindow.CanFinishDragFirst(false, [@"C:\data\a.txt", Path.Combine(Path.GetTempPath(), "7zE1", "b.txt")]));
}
