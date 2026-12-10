using Microsoft.UI.Xaml;

namespace X3Tool;

public partial class App : Application
{
    MainWindow? window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => File.WriteAllText(Path.Combine(Path.GetTempPath(), "x3tool-crash.txt"), e.Exception.ToString());
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = new MainWindow();
        window.Activate();
    }
}
