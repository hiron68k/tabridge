using System.Reflection;

namespace Tabridge;

public static class AppInfo
{
    /// <summary>"メジャー.マイナー.ビルド数" 形式（例: 0.0.12）。</summary>
    public static string Version
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v is null ? "?" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }
}
