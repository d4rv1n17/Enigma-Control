using System.Threading;
using System.Windows;

namespace EnigmaControl;

public partial class App : System.Windows.Application
{
    private Mutex? _mutex;
    private bool _ownsMutex;
    private EventWaitHandle? _openSignal;
    private RegisteredWaitHandle? _openListener;

    protected override void OnStartup(StartupEventArgs e)
    {
        var background = e.Args.Contains("--background", StringComparer.OrdinalIgnoreCase);
        if (!HubLink.EnsureLaunch(background))
        {
            Shutdown();
            return;
        }
        _openSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\EnigmaControl.OpenWindow");
        _mutex = new Mutex(true, "Local\\EnigmaControl.SingleInstance", out _ownsMutex);
        if (!_ownsMutex)
        {
            if (!background) _openSignal.Set();
            Shutdown();
            return;
        }

        base.OnStartup(e);
        var window = new MainWindow(background);
        MainWindow = window;
        window.Show();
        _openListener = ThreadPool.RegisterWaitForSingleObject(_openSignal, (_, _) =>
            Dispatcher.BeginInvoke(window.ShowFromTray), null, Timeout.Infinite, false);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _openListener?.Unregister(null);
        _openSignal?.Dispose();
        if (_ownsMutex) _mutex?.ReleaseMutex();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
