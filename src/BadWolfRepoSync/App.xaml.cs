using System.ComponentModel;
using System.Windows;

namespace BadWolfRepoSync;

public partial class App : System.Windows.Application
{
    private SingleInstance? instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        try
        {
            instance = new SingleInstance("BadWolfRepoSync");
            if (!instance.StartOrActivate())
            {
                Shutdown();
                return;
            }
        }
        catch (Exception ex) when (ex is TimeoutException or Win32Exception or UnauthorizedAccessException)
        {
            MessageBox.Show(ex.Message, "BadWolfRepoSync", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown();
            return;
        }

        base.OnStartup(e);
        var window = new MainWindow();
        MainWindow = window;
        instance.RegisterWindow(window, window.ActivateExistingInstance);
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
}
