using System.IO;
using System.Text.Json;
using CloudDesktop.Platform;

namespace CloudDesktop.App;

public sealed class AppSettings
{
    public string DownloadDir { get; set; } = DefaultDownloadDir;
    public string Server { get; set; } = "https://cherfam.ru";
    public bool ShowHidden { get; set; }
    public string Sort { get; set; } = "name";
    public string SortDir { get; set; } = "asc";

    public static string DefaultDownloadDir
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            return Directory.Exists(dir) ? dir : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(PortablePaths.SettingsPath))
            {
                var json = File.ReadAllText(PortablePaths.SettingsPath);
                var s = JsonSerializer.Deserialize<AppSettings>(json);
                if (s != null)
                {
                    if (string.IsNullOrWhiteSpace(s.DownloadDir) || !Directory.Exists(s.DownloadDir))
                        s.DownloadDir = DefaultDownloadDir;
                    if (string.IsNullOrWhiteSpace(s.Server)) s.Server = "https://cherfam.ru";
                    return s;
                }
            }
        }
        catch { /* повреждённые настройки — берём значения по умолчанию */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(PortablePaths.DataRoot);
            File.WriteAllText(PortablePaths.SettingsPath, JsonSerializer.Serialize(this,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* настройки не критичны */ }
    }
}
