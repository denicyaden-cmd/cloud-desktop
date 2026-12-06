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

        var session = new SessionState { Server = ServerBox.Text.Trim() };
        using var api = new CloudApi(session);
        try
        {
            await api.LoginAsync(login, password);
            SessionStore.Save(JsonSerializer.Serialize(new
            {
                server = session.Server,
                login = session.Login,
                csrf = session.Csrf,
                cookies = api.CookieHeader,
            }));
            new MainWindow(api, resetSession: () => SessionStore.Clear()).Show();
            Close();
        }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
        }
    }
}
