using System.Windows;
using System.Windows.Input;
using CloudDesktop.Core;

namespace CloudDesktop.App;

public sealed class FolderRow
{
    public CloudFile? File { get; init; }
    public string DisplayName { get; init; } = "";
    public long Id { get; init; }
}

public partial class FolderPickerWindow : Window
{
    private readonly CloudApi _api;
    private readonly Stack<long> _history = new();
    private long _folderId;

    public long SelectedFolderId { get; private set; }

    public FolderPickerWindow(CloudApi api, long startFolderId)
    {
        InitializeComponent();
        _api = api;
        _folderId = startFolderId;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            StatusText.Text = "";
            var crumbs = await _api.BreadcrumbsAsync(_folderId);
            PathText.Text = string.Join(" / ", crumbs.Select(c => c.Name));
            var items = await _api.ListAsync(_folderId, "name", "asc");
            FolderList.ItemsSource = items.Where(i => i.IsDir)
                .Select(i => new FolderRow { File = i, Id = i.Id, DisplayName = "📁 " + i.Name })
                .ToList();
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void Up_Click(object sender, RoutedEventArgs e)
    {
        if (_history.Count == 0) return;
        _folderId = _history.Pop();
        _ = LoadAsync();
    }

    private void List_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FolderList.SelectedItem is not FolderRow row || row.File == null) return;
        _history.Push(_folderId);
        _folderId = row.Id;
        _ = LoadAsync();
    }

    private void Select_Click(object sender, RoutedEventArgs e)
    {
        SelectedFolderId = _folderId;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
