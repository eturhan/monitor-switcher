using System.Globalization;
using System.Windows;

namespace MonitorSwitcher;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        bool startInTray = args.Contains(StartupRegistration.LaunchArgument, StringComparer.OrdinalIgnoreCase);
        using var showSettings = new EventWaitHandle(false, EventResetMode.AutoReset,
            @"Local\MonitorSwitcher.ShowSettings");
        using var instance = new Mutex(true, @"Local\MonitorSwitcher", out bool firstInstance);
        if (!firstInstance)
        {
            if (!startInTray)
                showSettings.Set();
            return;
        }

        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        System.Windows.Forms.Application.EnableVisualStyles();
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using var tray = new TrayApplication(new ProfileStore(ProfileStore.DefaultFolder));
        application.Startup += (_, _) => tray.Initialize(startInTray);
        var activation = ThreadPool.RegisterWaitForSingleObject(showSettings,
            (_, _) => application.Dispatcher.BeginInvoke(() => tray.OpenSettings()),
            null, Timeout.Infinite, executeOnlyOnce: false);
        try
        {
            application.Run();
        }
        finally
        {
            using var callbacksFinished = new ManualResetEvent(false);
            if (activation.Unregister(callbacksFinished))
                callbacksFinished.WaitOne();
        }
    }
}
