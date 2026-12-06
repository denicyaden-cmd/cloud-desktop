using System.Text.Json;
using System.Windows;
using CloudDesktop.Core;
using CloudDesktop.Platform;

namespace CloudDesktop.App;

public partial class LoginWindow : Window
{
    public LoginWindow()
    {
        InitializeComponent();
        var saved = SessionStore.Load();
        if (!string.IsNullOrEmpty(saved))
        {
            try
            {
                using var doc = JsonDocument.Parse(saved);
                var root = doc.RootElement;
                if (root.TryGetProperty("server", out var s)) ServerBox.Text = s.GetString() ?? ServerBox.Text;
                if (root.TryGetProperty("login", out var l)) LoginBox.Text = l.GetString() ?? "";
            }
            catch { /* повреждённая сессия — просто игнорируем */ }
        }
        Loaded += async (_, _) => await TryRestoreAsync();
    }

    private async Task TryRestoreAsync()
    {
        var saved = SessionStore.Load();
        if (string.IsNullOrEmpty(saved)) return;
        try
        {
            using var doc = JsonDocument.Parse(saved);
            var root = doc.RootElement;
            var server = root.TryGetProperty("server", out var s) ? s.GetString() : null;
            var cookies = root.TryGetProperty("cookies", out var c) ? c.GetString() : null;
            var csrf = root.TryGetProperty("csrf", out var t) ? t.GetString() : null;
            if (string.IsNullOrEmpty(server) || string.IsNullOrEmpty(cookies) || string.IsNullOrEmpty(csrf)) return;

            var session = new SessionState { Server = server, Csrf = csrf };
            var api = new CloudApi(session, cookies);
            try
            {
                await api.RefreshCsrfAsync();
            }
            catch
            {
                api.Dispose();
                throw;
            }
            new MainWindow(api, () => SessionStore.Clear()).Show();
            Close();
        }
        catch
        {
            /* сессия истекла — остаёмся на форме входа */
        }
    }

    private async void OnLogin(object sender, RoutedEventArgs e)
    {
        Status.Text = "";
        var login = LoginBox.Text.Trim();
        var password = PassBox.Password;
        if (login.Length == 0 || password.Length == 0)
        {
            Status.Text = "Введите логин и пароль";
            return;
        }

        CloudApi? api = null;
        try
        {
            var session = new SessionState { Server = ServerBox.Text.Trim() };
            api = new CloudApi(session);
            await api.LoginAsync(login, password);
            SessionStore.Save(JsonSerializer.Serialize(new
            {
                server = session.Server,
                login = session.Login,
                csrf = session.Csrf,
                cookies = api.CookieHeader,
            }));
            new MainWindow(api, () => SessionStore.Clear()).Show();
            Close();
        }
        catch (Exception ex)
        {
            api?.Dispose();
            Status.Text = ex.Message;
        }
    }
}
