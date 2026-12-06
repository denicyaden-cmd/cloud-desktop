using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using CloudDesktop.Core;

namespace CloudDesktop.App;

public partial class PreviewWindow : Window
{
    private readonly CloudApi _api;
    private readonly DownloadService _downloads;
    private readonly CloudFile _file;
    private readonly AppSettings _settings;
    private string _kind = "";
    private string? _rawUrl;

    public PreviewWindow(CloudApi api, DownloadService downloads, CloudFile file, AppSettings settings)
    {
        InitializeComponent();
        _api = api;
        _downloads = downloads;
        _file = file;
        _settings = settings;
        Title = file.Name;
        Loaded += async (_, _) => await LoadPreviewAsync();
    }

    private async Task LoadPreviewAsync()
    {
        try
        {
            var data = await _api.PreviewAsync(_file.Id);
            _kind = data.TryGetProperty("kind", out var kind) ? kind.GetString() ?? "" : "";
            _rawUrl = data.TryGetProperty("raw", out var raw) ? raw.GetString() : null;
            var thumb = data.TryGetProperty("thumb", out var t) ? t.GetString() : null;
            InfoText.Text = _kind;

            switch (_kind)
            {
                case "img":
                    await ShowImageAsync(thumb ?? _rawUrl);
                    break;
                case "video":
                    Placeholder.Text = "Видео — откройте в браузере или скачайте";
                    break;
                case "audio":
                    Placeholder.Text = "Аудио — откройте в браузере или скачайте";
                    break;
                case "text":
                case "doc":
                    await ShowTextAsync(_rawUrl);
                    break;
                default:
                    Placeholder.Text = "Предпросмотр для этого типа недоступен";
                    break;
            }
        }
        catch (Exception ex)
        {
            Placeholder.Text = ex.Message;
        }
    }

    private async Task ShowImageAsync(string? url)
    {
        if (string.IsNullOrEmpty(url)) return;
        var bytes = await _api.Http.GetByteArrayAsync(_downloads.AbsoluteUrl(url));
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = new MemoryStream(bytes);
        bmp.EndInit();
        bmp.Freeze();
        PreviewImage.Source = bmp;
        PreviewImage.Visibility = Visibility.Visible;
        Placeholder.Visibility = Visibility.Collapsed;
    }

    private async Task ShowTextAsync(string? url)
    {
        if (string.IsNullOrEmpty(url)) return;
        try
        {
            var text = await _api.Http.GetStringAsync(_downloads.AbsoluteUrl(url));
            if (text.Length > 2_000_000) text = text[..2_000_000] + "\n\n… (обрезано)";
            PreviewText.Text = text;
            PreviewText.Visibility = Visibility.Visible;
            Placeholder.Visibility = Visibility.Collapsed;
        }
        catch
        {
            Placeholder.Text = "Текст не удалось прочитать (возможно, это бинарный файл)";
        }
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = _file.Name,
            InitialDirectory = _settings.DownloadDir,
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            await _downloads.DownloadAsync(_file, dlg.FileName);
            InfoText.Text = "Сохранено: " + dlg.FileName;
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Скачивание"); }
    }

    private void OpenBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_rawUrl)) return;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            _downloads.AbsoluteUrl(_rawUrl)) { UseShellExecute = true });
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
