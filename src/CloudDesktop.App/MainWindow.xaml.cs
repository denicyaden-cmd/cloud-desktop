using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CloudDesktop.Core;

namespace CloudDesktop.App;

public sealed class FileRow
{
    public CloudFile File { get; }
    public FileRow(CloudFile file) => File = file;
    public string Name => (File.IsDir ? "📁 " : "") + File.Name;
    public string SizeText => File.IsDir ? "" : FormatSize(File.Size);
    public string ModifiedAt => File.ModifiedAt ?? "";
    public string Owner => File.OwnerName ?? File.Owner ?? "";
    private static string FormatSize(long size)
    {
        if (size < 1024) return $"{size} Б";
        if (size < 1024 * 1024) return $"{size / 1024.0:F1} КБ";
        if (size < 1024L * 1024 * 1024) return $"{size / 1048576.0:F1} МБ";
        return $"{size / 1073741824.0:F2} ГБ";
    }
}

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private readonly CloudApi _api;
    private readonly UploadQueue _queue;
    private readonly DownloadService _downloads;
    private readonly Action _resetSession;
    private readonly Stack<(long Id, bool CanWrite)> _history = new();
    private AppSettings _settings;
    private long _folderId;
    private string _section = "files";
    private bool _canWrite = true;
    private string _quotaText = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string QuotaText
    {
        get => _quotaText;
        private set
        {
            _quotaText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(QuotaText)));
        }
    }

    public MainWindow(CloudApi api, Action resetSession)
    {
        InitializeComponent();
        _api = api;
        _resetSession = resetSession;
        _queue = new UploadQueue(api);
        _downloads = new DownloadService(api);
        _settings = AppSettings.Load();
        DataContext = this;
        _queue.Changed += () => Dispatcher.BeginInvoke(UpdateProgress);
        Loaded += async (_, _) => await LoadAsync();
        Closed += (_, _) => _api.Dispose();
        Closing += (_, e) =>
        {
            if (_queue.Items.Any(i => i.Status is UploadStatus.Running or UploadStatus.Waiting))
                if (MessageBox.Show("Идёт загрузка. Закрыть и остановить её?", "Облако",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
            _queue.CancelAll();
        };
    }

    private string SectionTitle => _section switch
    {
        "recent" => "Недавние",
        "photos" => "Фото",
        "docs" => "Документы",
        "fav" => "Избранное",
        "shared" => "Доступные мне",
        "trash" => "Корзина",
        _ => "Мои файлы",
    };

    private async Task LoadAsync()
    {
        try
        {
            StatusText.Text = "Загрузка…";
            var files = _section switch
            {
                "recent" => await _api.ListAsync(0, "date", "desc"),
                "photos" => (await _api.GetAsync("library", new Dictionary<string, object?> { ["kind"] = "media" }))
                    .GetProperty("items").Deserialize<List<CloudFile>>() ?? new(),
                "docs" => (await _api.GetAsync("library", new Dictionary<string, object?> { ["kind"] = "docs" }))
                    .GetProperty("items").Deserialize<List<CloudFile>>() ?? new(),
                "fav" => await _api.FavoritesAsync(),
                "shared" => (await _api.GetAsync("shared_in")).GetProperty("items").Deserialize<List<CloudFile>>() ?? new(),
                "trash" => (await _api.GetAsync("trash")).GetProperty("items").Deserialize<List<CloudFile>>() ?? new(),
                _ => await _api.ListAsync(_folderId, "name", "asc",
                    SearchBox.Text.Length > 0 ? SearchBox.Text : null),
            };
            FileGrid.ItemsSource = files.Select(f => new FileRow(f)).ToList();
            BackButton.IsEnabled = _history.Count > 0;
            EmptyTrashButton.Visibility = _section == "trash" ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Text = $"{files.Count} объектов";
            await UpdatePathAsync();
            await UpdateQuotaAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            if (ex is ApiException { Status: System.Net.HttpStatusCode.Unauthorized })
            {
                _resetSession();
                new LoginWindow().Show();
                Close();
            }
        }
    }

    private async Task UpdatePathAsync()
    {
        if (_section != "files")
        {
            PathText.Text = SectionTitle;
            return;
        }
        try
        {
            var crumbs = await _api.BreadcrumbsAsync(_folderId);
            PathText.Text = crumbs.Count > 0
                ? string.Join(" / ", crumbs.Select(c => c.Name))
                : "Мои файлы";
        }
        catch { PathText.Text = "Мои файлы"; }
    }

    private async Task UpdateQuotaAsync()
    {
        try
        {
            var q = await _api.QuotaAsync();
            var used = q.GetProperty("used").GetInt64();
            if (q.TryGetProperty("unlimited", out var un) && un.GetBoolean())
            {
                QuotaText = $"Занято {FormatSize(used)}";
                return;
            }
            var quota = q.TryGetProperty("quota", out var qq) ? qq.GetInt64() : 0;
            QuotaText = quota > 0
                ? $"{FormatSize(used)} из {FormatSize(quota)}"
                : $"Занято {FormatSize(used)}";
        }
        catch { QuotaText = ""; }
    }

    private static string FormatSize(long size)
    {
        if (size < 1024) return $"{size} Б";
        if (size < 1024 * 1024) return $"{size / 1024.0:F1} КБ";
        if (size < 1024L * 1024 * 1024) return $"{size / 1048576.0:F1} МБ";
        return $"{size / 1073741824.0:F2} ГБ";
    }

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavList.SelectedIndex < 0) return;
        _section = NavList.SelectedIndex switch
        {
            0 => "files", 1 => "recent", 2 => "photos", 3 => "docs",
            4 => "fav", 5 => "shared", 6 => "trash", _ => "files",
        };
        _canWrite = true;
        if (_section == "files")
        {
            _folderId = 0;
            _history.Clear();
        }
        _ = LoadAsync();
    }

    private void Grid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FileGrid.SelectedItem is not FileRow row) return;
        if (row.File.IsDir) Navigate(row.File);
        else _ = OpenFileAsync(row.File);
    }

    private void Navigate(CloudFile folder)
    {
        _history.Push((_folderId, _canWrite));
        _folderId = folder.Id;
        _canWrite = folder.SharedWithMe ? folder.CanWrite : _canWrite;
        _section = "files";
        if (NavList.SelectedIndex == 0)
            _ = LoadAsync();
        else
            NavList.SelectedIndex = 0;
    }

    private List<FileRow> SelectedRows() => FileGrid.SelectedItems.Cast<FileRow>().ToList();

    private bool EnsureWritable()
    {
        if (_canWrite) return true;
        MessageBox.Show("Эта папка доступна только для чтения", "Облако",
            MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        if (FileGrid.SelectedItem is not FileRow row) return;
        if (row.File.IsDir) Navigate(row.File);
        else await OpenFileAsync(row.File);
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (FileGrid.SelectedItem is not FileRow row || row.File.IsDir) return;
        new PreviewWindow(_api, _downloads, row.File, _settings) { Owner = this }.ShowDialog();
    }

    private async void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureWritable()) return;
        var rows = SelectedRows();
        if (rows.Count != 1) return;
        var name = Prompt("Переименовать", rows[0].File.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            await _api.RenameAsync(rows[0].File.Id, name);
            await LoadAsync();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void Trash_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureWritable()) return;
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        if (MessageBox.Show($"Поместить в корзину: {rows.Count}?", "Облако",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            await _api.TrashAsync(rows.Select(r => r.File.Id));
            await LoadAsync();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        try
        {
            await _api.RestoreAsync(rows.Select(r => r.File.Id));
            await LoadAsync();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void Destroy_Click(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        if (MessageBox.Show($"Удалить навсегда: {rows.Count}? Это необратимо.", "Облако",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            await _api.DestroyAsync(rows.Select(r => r.File.Id));
            await LoadAsync();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void EmptyTrash_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Очистить корзину полностью? Это необратимо.", "Корзина",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            await _api.TrashEmptyAsync();
            await LoadAsync();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void Properties_Click(object sender, RoutedEventArgs e)
    {
        if (FileGrid.SelectedItem is not FileRow row) return;
        var f = row.File;
        MessageBox.Show(
            $"Имя: {f.Name}\nТип: {(f.IsDir ? "папка" : f.Mime ?? f.Ext ?? "файл")}\n" +
            $"Размер: {(f.IsDir ? "—" : row.SizeText)}\nИзменён: {f.ModifiedAt}\nПуть: {f.Path}" +
            (string.IsNullOrEmpty(row.Owner) ? "" : $"\nВладелец: {row.Owner}"),
            "Свойства", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && _canWrite)
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (!_canWrite) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;
        _queue.Add(paths, _folderId);
        StatusText.Text = $"В очереди: {paths.Length}";
    }

    private async Task OpenFileAsync(CloudFile file)
    {
        try
        {
            var url = string.IsNullOrEmpty(file.Raw) ? await _api.DownloadUrlAsync(file.Id) : file.Raw;
            if (!string.IsNullOrEmpty(url))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    _downloads.AbsoluteUrl(url)) { UseShellExecute = true });
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_history.Count == 0) return;
        var (id, canWrite) = _history.Pop();
        _folderId = id;
        _canWrite = canWrite;
        _ = LoadAsync();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (NavList.SelectedIndex != 0) NavList.SelectedIndex = 0;
            else _ = LoadAsync();
        }
    }

    private void Upload_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureWritable()) return;
        var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Выберите файлы" };
        if (dlg.ShowDialog() != true) return;
        _queue.Add(dlg.FileNames, _folderId);
        StatusText.Text = $"В очереди: {dlg.FileNames.Length}";
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        if (rows.Count > 1 || rows[0].File.IsDir)
        {
            DownloadZip_Click(sender, e);
            return;
        }
        var file = rows[0].File;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = file.Name,
            InitialDirectory = _settings.DownloadDir,
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            StatusText.Text = "Скачивание…";
            await _downloads.DownloadAsync(file, dlg.FileName,
                new Progress<long>(n => Dispatcher.Invoke(() => StatusText.Text = $"Скачано {FormatSize(n)}")));
            StatusText.Text = "Готово: " + dlg.FileName;
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void DownloadZip_Click(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        var baseName = rows.Count == 1 ? rows[0].File.Name : $"cloud-{DateTime.Now:yyyyMMdd-HHmm}";
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = baseName + ".zip",
            Filter = "ZIP-архив (*.zip)|*.zip",
            InitialDirectory = _settings.DownloadDir,
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            StatusText.Text = "Готовим архив…";
            await _downloads.DownloadZipAsync(rows.Select(r => r.File.Id), dlg.FileName,
                new Progress<long>(n => Dispatcher.Invoke(() => StatusText.Text = $"Архив: {FormatSize(n)}")));
            StatusText.Text = "Готово: " + dlg.FileName;
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void Move_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureWritable()) return;
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        var picker = new FolderPickerWindow(_api, _folderId) { Owner = this };
        if (picker.ShowDialog() != true) return;
        try
        {
            await _api.MoveAsync(rows.Select(r => r.File.Id), picker.SelectedFolderId);
            await LoadAsync();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void Copy_Click(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        var picker = new FolderPickerWindow(_api, _folderId) { Owner = this };
        if (picker.ShowDialog() != true) return;
        try
        {
            await _api.CopyAsync(rows.Select(r => r.File.Id), picker.SelectedFolderId);
            await LoadAsync();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void Share_Click(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows();
        if (rows.Count != 1) return;
        if (rows[0].File.SharedWithMe)
        {
            MessageBox.Show("Это чужой файл — доступом управляет владелец", "Доступ");
            return;
        }
        new SharesWindow(_api, rows[0].File) { Owner = this }.ShowDialog();
    }

    private async void Favorite_Click(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        var on = _section != "fav";
        try
        {
            await _api.FavSetAsync(rows.Select(r => r.File.Id), on);
            if (_section == "fav") await LoadAsync();
            StatusText.Text = on ? "Добавлено в избранное" : "Удалено из избранного";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void Mkdir_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureWritable()) return;
        var name = Prompt("Новая папка", "Новая папка");
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            await _api.MkdirAsync(_folderId, name);
            await LoadAsync();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void Uploads_Click(object sender, RoutedEventArgs e) =>
        new UploadsWindow(_queue) { Owner = this }.Show();

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        var win = new SettingsWindow(_settings, _api.Session.Server) { Owner = this };
        if (win.ShowDialog() == true)
        {
            _settings = AppSettings.Load();
            await UpdateQuotaAsync();
        }
    }

    private static string? Prompt(string title, string initial)
    {
        var win = new Window
        {
            Title = title,
            Width = 360,
            Height = 150,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
        };
        var panel = new StackPanel { Margin = new Thickness(16) };
        var box = new TextBox { Text = initial, Height = 28, Margin = new Thickness(0, 0, 0, 12) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = "OK", Width = 80, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "Отмена", Width = 80, IsCancel = true };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        win.Content = panel;
        string? result = null;
        ok.Click += (_, _) => { result = box.Text; win.Close(); };
        win.ShowDialog();
        return string.IsNullOrWhiteSpace(result) ? null : result.Trim();
    }

    private void UpdateProgress()
    {
        var active = _queue.Items.Where(i => i.Status is UploadStatus.Running or UploadStatus.Waiting).ToList();
        if (active.Count == 0)
        {
            Progress.Value = 0;
            ProgressText.Text = "";
            return;
        }
        var avg = active.Average(i => i.Percent);
        Progress.Value = avg;
        ProgressText.Text = $"Загрузка {active.Count}: {avg:F0}%";
    }
}
