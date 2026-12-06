using System.Windows;
using CloudDesktop.Core;

namespace CloudDesktop.App;

public sealed class GrantRow
{
    public long UserId { get; init; }
    public string Username { get; init; } = "";
    public string Name { get; init; } = "";
    public bool CanWrite { get; init; }
    public string CanWriteText => CanWrite ? "да" : "нет";
}

public sealed class UserChoice
{
    public long Id { get; init; }
    public string Username { get; init; } = "";
    public string Display => $"{Username} ({Id})";
}

public partial class SharesWindow : Window
{
    private readonly CloudApi _api;
    private readonly CloudFile _file;

    public SharesWindow(CloudApi api, CloudFile file)
    {
        InitializeComponent();
        _api = api;
        _file = file;
        TitleText.Text = $"Доступ к «{file.Name}»";
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var users = await _api.UsersListAsync();
            var list = new List<UserChoice>();
            if (users.TryGetProperty("users", out var arr))
                foreach (var u in arr.EnumerateArray())
                    list.Add(new UserChoice
                    {
                        Id = u.GetProperty("id").GetInt64(),
                        Username = u.GetProperty("username").GetString() ?? "",
                    });
            UserBox.ItemsSource = list;

            var data = await _api.ShareUsersAsync(_file.Id);
            var grants = new List<GrantRow>();
            if (data.TryGetProperty("grants", out var gr))
                foreach (var g in gr.EnumerateArray())
                    grants.Add(new GrantRow
                    {
                        UserId = g.GetProperty("user_id").GetInt64(),
                        Username = g.GetProperty("username").GetString() ?? "",
                        Name = g.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                        CanWrite = g.TryGetProperty("can_write", out var cw) && cw.GetBoolean(),
                    });
            GrantsGrid.ItemsSource = grants;
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void Grant_Click(object sender, RoutedEventArgs e)
    {
        if (UserBox.SelectedItem is not UserChoice user) { StatusText.Text = "Выберите пользователя"; return; }
        try
        {
            await _api.ShareUserSetAsync(_file.Id, user.Id, WriteBox.IsChecked == true);
            StatusText.Text = "";
            await LoadAsync();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void Revoke_Click(object sender, RoutedEventArgs e)
    {
        if (GrantsGrid.SelectedItem is not GrantRow grant) { StatusText.Text = "Выберите запись"; return; }
        try
        {
            await _api.ShareUserRemoveAsync(_file.Id, grant.UserId);
            StatusText.Text = "";
            await LoadAsync();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
