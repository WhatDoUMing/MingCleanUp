using MingCleanUp.Services;
using System.IO;
using System.Windows;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("MingCleanUp.UiTests")]

namespace MingCleanUp;

public partial class App : Application
{
    private Mutex? mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        mutex = new Mutex(true, @"Local\MingCleanUp.Client." + Environment.UserName, out bool first);
        if (!first)
        {
            MessageBox.Show("MingCleanUp 已打开，请切换到原来的窗口。", "MingCleanUp");
            Shutdown();
            return;
        }
        try
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MingCleanUp");
            var window = new MainWindow(new LocalStore(root));
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法启动。{ex.Message}", "MingCleanUp", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        mutex?.Dispose();
        base.OnExit(e);
    }
}
