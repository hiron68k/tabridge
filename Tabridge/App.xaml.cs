using Microsoft.UI.Xaml;

namespace Tabridge;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        TestHost.ParseArgs(); // 設定ファイルの読み込み前に、テストモードの指定を反映する
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var window = new MainWindow();
        _window = window;

        if (TestHost.Enabled)
        {
            // テストモード: フォーカスを奪わずに表示し、操作・撮影用の名前付きパイプを開く
            window.AppWindow.Show(false);
            TestHost.Start(window);
        }
        else
        {
            window.Activate();
        }
    }
}
