using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nexus.Browser.Browsing;

namespace Nexus.Browser.Pages;

public partial class DownloadsPage : UserControl
{
    public DownloadsPage()
    {
        InitializeComponent();
        var items = App.Current.Downloads.Items;
        Entries.ItemsSource = items;
        Loaded += (_, _) => { items.CollectionChanged += OnItemsChanged; ShowEmpty(); };
        Unloaded += (_, _) => items.CollectionChanged -= OnItemsChanged;
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => ShowEmpty();

    private void ShowEmpty() =>
        Empty.Visibility = App.Current.Downloads.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private static DownloadItem? Of(object sender) => (sender as FrameworkElement)?.DataContext as DownloadItem;
    private void OnOpenClick(object sender, RoutedEventArgs e) => Of(sender)?.Open();
    private void OnFolderClick(object sender, RoutedEventArgs e) => Of(sender)?.ShowInFolder();
    private void OnPauseClick(object sender, RoutedEventArgs e) => Of(sender)?.TogglePause();
    private void OnCancelClick(object sender, RoutedEventArgs e) => Of(sender)?.Cancel();
    private void OnClearClick(object sender, RoutedEventArgs e) => App.Current.Downloads.ClearFinished();
    private void OnRemoveClick(object sender, RoutedEventArgs e) { if (Of(sender) is { } item) App.Current.Downloads.Remove(item); }

    private void OnRetryClick(object sender, RoutedEventArgs e)
    {
        if (Of(sender) is not { } item || Window.GetWindow(this) is not MainWindow window) return;
        App.Current.Downloads.Remove(item);
        window.OpenUrl(item.Record.Url, background: true, window.Selected);
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Of(e.OriginalSource) is { IsCompleted: true } item) item.Open();
    }
}
