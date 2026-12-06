using System.IO;
using System.Windows;
using CloudDesktop.Platform;

namespace CloudDesktop.App;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;

    public AppSettings Result { get; }

    public SettingsWindow(AppSettings settings, string server)
    {
        InitializeComponent();
        _settings = settings;
        Result = new AppSettings
        {
            DownloadDir = settings.DownloadDir,
            Server = settings.Server,
            ShowHidden = settings.ShowHidden,
            Sort = settings.Sort,
            SortDir = settings.SortDir,
        };
        DownloadBox.Text = settings.DownloadDir;
        ServerText.Text = server;
        UpdateCacheText();
    }

    private void UpdateCacheText()
    {
        try
        {
            var dir = new DirectoryInfo(PortablePaths.ThumbsDir);
            var size = dir.Exists ? dir.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;
            CacheText.Text = $"Миниатюры: {size / 1048576.0:F1} МБ";
        }
        catch { CacheText.Text = ""; }
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Папка для скачивания" };
        if (dlg.ShowDialog() == true)
            DownloadBox.Text = dlg.FolderName;
    }

    private void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = new DirectoryInfo(PortablePaths.ThumbsDir);
            if (dir.Exists)
                foreach (var file in dir.EnumerateFiles("*", SearchOption.AllDirectories))
                    file.Delete();
            UpdateCacheText();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Кэш", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var dir = DownloadBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            MessageBox.Show("Укажите существующую папку для скачивания", "Настройки",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Result.DownloadDir = dir;
        Result.Save();
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
