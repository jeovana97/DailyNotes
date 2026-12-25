using System.Windows;

namespace DailyNotes.Installer;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var initialDir = InstallerEngine.ResolveInitialInstallDir(e.Args);
        var autoInstall = InstallerEngine.HasFlag(e.Args, "--auto-install");

        var win = new InstallerWindow(initialDir, autoInstall);
        MainWindow = win;
        win.Show();
    }
}
