using System.IO;
using System.Windows;
using System.Windows.Threading;
using CloudDesktop.Platform;

namespace CloudDesktop.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            var dir = PortablePaths.LogsDir;
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {args.Exception}\n");
            MessageBox.Show("Произошла ошибка. Подробности — в journal/logs/crash.log", "Облако",
                MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        PortablePaths.Initialize();
        base.OnStartup(e);
        new LoginWindow().Show();
    }
}
