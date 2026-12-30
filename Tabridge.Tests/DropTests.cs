using Windows.ApplicationModel.DataTransfer.DragDrop;

namespace Tabridge.Tests;

public class DropTests
{
    private static readonly string[] InFolder = [@"C:\a\b.txt"];

    [Fact]
    public void 同じフォルダーへの左ドロップは何もしない()
    {
        Assert.True(MainWindow.IsNoOpDrop(DragDropModifiers.None, InFolder, @"C:\a"));
        Assert.True(MainWindow.IsNoOpDrop(DragDropModifiers.Shift, InFolder, @"C:\a"));
    }

    [Fact]
    public void 同じフォルダーでもCtrlならコピーする()
    {
        Assert.False(MainWindow.IsNoOpDrop(DragDropModifiers.Control, InFolder, @"C:\a"));
        Assert.False(MainWindow.ShouldMove(DragDropModifiers.Control, InFolder, @"C:\a"));
    }

    [Fact]
    public void 別のフォルダーへは今まで通り()
    {
        Assert.False(MainWindow.IsNoOpDrop(DragDropModifiers.None, InFolder, @"C:\c"));
        Assert.True(MainWindow.ShouldMove(DragDropModifiers.None, InFolder, @"C:\c"));
        Assert.False(MainWindow.ShouldMove(DragDropModifiers.None, InFolder, @"D:\c"));
    }
}
