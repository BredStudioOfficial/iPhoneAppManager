using System.Windows;
using App.Infrastructure;

namespace App.UI;

public partial class DesktopApp : System.Windows.Application
{
    Mutex? singleton;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        singleton = new Mutex(true, "Local\\iPhoneAppManager-" + Environment.UserName, out var first);
        if (!first) { MessageBox.Show("iPhone App Manager уже запущен.", "iPhone App Manager"); Shutdown(); return; }
        DispatcherUnhandledException += (s, a) => { MessageBox.Show(SafeLog.Describe(a.Exception), "iPhone App Manager"); a.Handled = true; };
        try { var window = new MainWindow(); MainWindow = window; window.Show();
            if(e.Args.Length==2&&e.Args[0]=="--update-health") {
                var root=Environment.GetEnvironmentVariable("IPHONE_APP_MANAGER_DATA")??System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"iPhoneAppManager");
                var marker=System.IO.Path.GetFullPath(e.Args[1]);var updatesRoot=System.IO.Path.GetFullPath(System.IO.Path.Combine(root,"updates"))+System.IO.Path.DirectorySeparatorChar;
                if(marker.StartsWith(updatesRoot,StringComparison.OrdinalIgnoreCase)&&System.IO.Path.GetFileName(marker)=="launch-ok.txt")window.ContentRendered+=(_,_)=>System.IO.File.WriteAllText(marker,App.Updates.ProductVersion.Current);
            }
        } catch (Exception ex) { MessageBox.Show(SafeLog.Describe(ex), "Не удалось запустить программу"); Shutdown(1); }
    }
    protected override void OnExit(ExitEventArgs e) { singleton?.Dispose(); base.OnExit(e); }
}
