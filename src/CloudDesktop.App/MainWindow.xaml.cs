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
    private static string FormatSize(long size)
    {
        if (size < 1024) return $"{size} Б";
        if (size < 1024 * 1024) return $"{size / 1024.0:F1} КБ";
        if (size < 1024L * 1024 * 1024) return $"{size / 1048576.0:F1} МБ";
        return $"{size / 1073741824.0:F2} ГБ";
    }
}

public partial class MainWindow : Window
{
    private readonly CloudApi _api;
    private readonly UploadQueue _queue;
    private readonly DownloadService _downloads;
    private readonly Action _resetSession;
    private readonly Stack<long> _history = new();
    private long _folderId;
    private string _section = "files";

    public string QuotaText => "";

    public MainWindow(CloudApi api, Action resetSession)
    {
        InitializeComponent();
        _api = api;
        _resetSession = resetSession;
        _queue = new UploadQueue(api);
        _downloads = new DownloadService(api);
        DataContext = this;
        _queue.Changed += () => Dispatcher.Invoke(UpdateProgress);
        Loaded += async (_, _) => await LoadAsync();
        Closed += (_, _) => _api.Dispose();
        Closing += (_, e) =>
        {
            if (_queue.Items.Any(i => i.Status is UploadStatus.Running or UploadStatus.Waiting))
                if (MessageBox.Show("Идёт загрузка. Закрыть и остановить её?", "Облако",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    e.Cancel = true;
        };
    }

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
                "shared" => (await _api.GetAsync("shared_in")).GetProperty("items").Deserialize<List<CloudFile>>() ?? new(),
                "trash" => (await _api.GetAsync("trash")).GetProperty("items").Deserialize<List<CloudFile>>() ?? new(),
                _ => await _api.ListAsync(_folderId, "name", "asc",
                    SearchBox.Text.Length > 0 ? SearchBox.Text : null),
            };
            FileGrid.ItemsSource = files.Select(f => new FileRow(f)).ToList();
            BackButton.IsEnabled = _history.Count > 0;
            StatusText.Text = $"{files.Count} объектов";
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

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_api == null || NavList.SelectedIndex < 0) return;
        _section = NavList.SelectedIndex switch
        {
            0 => "files", 1 => "recent", 2 => "photos", 3 => "docs", 4 => "shared", 5 => "trash", _ => "files",
        };
        if (_section == "files") _folderId = 0;
        _ = LoadAsync();
    }

    private void Grid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FileGrid.SelectedItem is not FileRow row) return;
        if (row.File.IsDir) Navigate(row.File.Id);
        else _ = OpenFileAsync(row.File);
    }

    private void Navigate(long folderId)
    {
        _history.Push(_folderId);
        _folderId = folderId;
        _section = "files";
        NavList.SelectedIndex = 0;
        _ = LoadAsync();
    }

    private List<FileRow> SelectedRows() =>
        FileGrid.SelectedItems.Cast<FileRow>().ToList();

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        if (FileGrid.SelectedItem is not FileRow row) return;
        if (row.File.IsDir) Navigate(row.File.Id);
        else await OpenFileAsync(row.File);
    }

    private async void Rename_Click(object sender, RoutedEventArgs e)
    {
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

    private void Properties_Click(object sender, RoutedEventArgs e)
    {
        if (FileGrid.SelectedItem is not FileRow row) return;
        var f = row.File;
        MessageBox.Show(
            $"Имя: {f.Name}\nТип: {(f.IsDir ? "папка" : f.Mime ?? f.Ext ?? "файл")}\n" +
            $"Размер: {(f.IsDir ? "—" : row.SizeText)}\nИзменён: {f.ModifiedAt}\nПуть: {f.Path}",
            "Свойства", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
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
            {
                var full = url.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? url : new Uri(new Uri(_api.Session.Server), url).ToString();
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(full) { UseShellExecute = true });
            }
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_history.Count == 0) return;
        _folderId = _history.Pop();
        _ = LoadAsync();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { _section = "files"; _ = LoadAsync(); }
    }

    private void Upload_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Выберите файлы" };
        if (dlg.ShowDialog() != true) return;
        _queue.Add(dlg.FileNames, _folderId);
        StatusText.Text = $"В очереди: {dlg.FileNames.Length}";
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (FileGrid.SelectedItem is not FileRow row || row.File.IsDir) return;
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = row.File.Name, Title = "Сохранить как" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            StatusText.Text = "Скачивание…";
            await _downloads.DownloadAsync(row.File, dlg.FileName,
                new Progress<long>(n => Dispatcher.Invoke(() => StatusText.Text = $"Скачано {n / 1048576.0:F1} МБ")));
            StatusText.Text = "Готово: " + dlg.FileName;
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void Mkdir_Click(object sender, RoutedEventArgs e)
    {
        var name = Prompt("Новая папка", "Новая папка");
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            await _api.MkdirAsync(_folderId, name);
            await LoadAsync();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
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
        if (active.Count == 0) { Progress.Value = 0; ProgressText.Text = ""; return; }
        var avg = active.Average(i => i.Percent);
        Progress.Value = avg;
        ProgressText.Text = $"Загрузка {active.Count}: {avg:F0}%";
    }
}
