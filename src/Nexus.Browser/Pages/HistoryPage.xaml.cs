using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Nexus.Browser.Pages;

public sealed record HistoryRow(HistoryEntry Entry, string Day)
{
    public string Time => Entry.Time.ToLocalTime().ToString("t");
    public string Title => Entry.Title.Length > 0 ? Entry.Title : Address;
    public string Address => Omnibox.Display(Entry.Url);
    public ImageSource? Icon => App.Current.Favicons.Get(Entry.Url);
}

public partial class HistoryPage : UserControl
{
    private readonly MainWindow _window;
    private readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(200) };

    public HistoryPage(MainWindow window)
    {
        _window = window;
        InitializeComponent();
        _typing.Tick += (_, _) => { _typing.Stop(); Reload(); };
        Query.TextChanged += (_, _) => { _typing.Stop(); _typing.Start(); };
        Loaded += (_, _) => Reload();
    }

    private async void Reload()
    {
        var (history, query) = (App.Current.History, Query.Text);
        var entries = await Task.Run(() => history.Search(query, 2000));
        var rows = new List<HistoryRow>(entries.Count);
        var last = default(DateTime);
        foreach (var entry in entries)
        {
            var day = entry.Time.ToLocalTime().Date;
            rows.Add(new HistoryRow(entry, day == last ? "" : NameOf(day)));
            last = day;
        }
        Entries.ItemsSource = rows;
        Empty.Text = query.Length > 0 ? "Нічого не знайдено." : "Тут з'являться відвідані сторінки.";
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string NameOf(DateTime day) =>
        day == DateTime.Today ? "Сьогодні" : day == DateTime.Today.AddDays(-1) ? "Учора" : day.ToString("D");

    private void Open(bool background)
    {
        if (Entries.SelectedItem is HistoryRow row) _window.OpenUrl(row.Entry.Url, background);
    }

    private void OnListClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is HistoryRow) Open(Keyboard.Modifiers == ModifierKeys.Control);
    }

    private void OnListMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && (e.OriginalSource as FrameworkElement)?.DataContext is HistoryRow row)
            _window.OpenUrl(row.Entry.Url, background: true);
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.OriginalSource is ListBoxItem) Open(false);
        else if (e.Key == Key.Delete && Entries.SelectedItem is HistoryRow row) Remove(row);
        else return;
        e.Handled = true;
    }

    private void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is HistoryRow row) Remove(row);
    }

    private void Remove(HistoryRow row)
    {
        App.Current.History.Remove(row.Entry);
        Reload();
    }

    private void OnClearClick(object sender, RoutedEventArgs e) => _window.OpenInternal(InternalPages.Settings);
}
