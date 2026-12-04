using System.Threading;
namespace BadWolfRepoSync;
public partial class App : System.Windows.Application
{
    private Mutex? mutex;
    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        mutex = new Mutex(true, @"Local\BadWolfRepoSync", out bool first);
        if (!first)
        {
            System.Windows.MessageBox.Show("BadWolfRepoSync is already running.");
            Shutdown();
            return;
        }
        base.OnStartup(e);
    }
    protected override void OnExit(System.Windows.ExitEventArgs e)
    {
        mutex?.Dispose();
        base.OnExit(e);
    }
}