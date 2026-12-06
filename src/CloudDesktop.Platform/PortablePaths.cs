using System.IO;
using System.Security.Cryptography;

namespace CloudDesktop.Platform;

public static class PortablePaths
{
    public static string DataRoot { get; private set; } = "";

    public static void Initialize()
    {
        var besideExe = Path.Combine(AppContext.BaseDirectory, "data");
        if (CanWrite(besideExe))
        {
            DataRoot = besideExe;
        }
        else
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            DataRoot = Path.Combine(local, "ChDV", "CloudDesktop");
        }
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(Path.Combine(DataRoot, "cache"));
        Directory.CreateDirectory(Path.Combine(DataRoot, "thumbs"));
        Directory.CreateDirectory(Path.Combine(DataRoot, "logs"));
    }

    private static bool CanWrite(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".write-probe");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    public static string SettingsPath => Path.Combine(DataRoot, "settings.json");
    public static string SessionPath => Path.Combine(DataRoot, "session.dat");
    public static string CachePath => Path.Combine(DataRoot, "cache", "cache.db");
    public static string ThumbsDir => Path.Combine(DataRoot, "thumbs");
    public static string LogsDir => Path.Combine(DataRoot, "logs");
}

public static class SessionStore
{
    public static void Save(string json)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
        var protectedBytes = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(PortablePaths.SessionPath, protectedBytes);
    }

    public static string? Load()
    {
        var path = PortablePaths.SessionPath;
        if (!File.Exists(path)) return null;
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            return System.Text.Encoding.UTF8.GetString(bytes);
        }
        catch { return null; }
    }

    public static void Clear()
    {
        if (File.Exists(PortablePaths.SessionPath)) File.Delete(PortablePaths.SessionPath);
    }
}
