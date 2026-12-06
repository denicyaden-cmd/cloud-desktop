using System.Windows;
using CloudDesktop.Core;

namespace CloudDesktop.App;

public partial class UploadsWindow : Window
{
    private readonly UploadQueue _queue;

    public UploadsWindow(UploadQueue queue)
    {
        InitializeComponent();
        _queue = queue;
        _queue.Changed += Refresh;
        Closed += (_, _) => _queue.Changed -= Refresh;
        Refresh();
    }

    private void Refresh()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(Refresh);
            return;
        }
        var selected = (Grid.SelectedItem as UploadItem)?.Id;
        Grid.ItemsSource = _queue.Items.ToList();
        if (selected != null)
            Grid.SelectedItem = _queue.Items.FirstOrDefault(i => i.Id == selected);
    }

    private UploadItem? Selected => Grid.SelectedItem as UploadItem;

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } item) _queue.Pause(item.Id);
    }

    private void Resume_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } item) _queue.Retry(item.Id);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } item) _queue.Cancel(item.Id);
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => _queue.ClearFinished();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
