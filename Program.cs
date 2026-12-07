using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WinRT;
using ZapretFK.Services;

namespace ZapretFK;

public static class Program
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Any(a => a.Equals("--tg-proxy-daemon", StringComparison.OrdinalIgnoreCase)))
        {
            TgProxyDaemonHost.Run();
            return;
        }

        try
        {
            SetCurrentProcessExplicitAppUserModelID("ZapretFK.App");
        }
        catch
        {
        }

        ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new App();
        });
    }
}
