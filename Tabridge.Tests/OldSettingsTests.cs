namespace Tabridge.Tests;

public class OldSettingsTests
{
    [Fact]
    public void 以前の名前の設定は_新しいフォルダーが無いときだけ写す()
    {
        var root = Directory.CreateTempSubdirectory("tabridge-old-").FullName;
        try
        {
            var old = Directory.CreateDirectory(Path.Combine(root, "old")).FullName;
            var folder = Path.Combine(root, "new");
            File.WriteAllText(Path.Combine(old, "settings.json"), "1");
            File.WriteAllText(Path.Combine(old, "bookmarks.json"), "2");

            AppSettings.CopyOldSettings(old, folder);
            Assert.Equal("1", File.ReadAllText(Path.Combine(folder, "settings.json")));
            Assert.Equal("2", File.ReadAllText(Path.Combine(folder, "bookmarks.json")));
            Assert.True(File.Exists(Path.Combine(old, "settings.json")));

            File.WriteAllText(Path.Combine(old, "settings.json"), "3");
            AppSettings.CopyOldSettings(old, folder);
            Assert.Equal("1", File.ReadAllText(Path.Combine(folder, "settings.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
