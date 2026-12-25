using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Nexus.Browser.Pages;

public sealed record BookmarkRow(Bookmark Bookmark)
{
    public string Title => Bookmark.Title;
    public string Address => Omnibox.Display(Bookmark.Url);
    public string Folder => Bookmark.Folder;
    public ImageSource? Icon => App.Current.Favicons.Get(Bookmark.Url);
}

public partial class BookmarksPage : UserControl
{
    private readonly MainWindow _window;

    public BookmarksPage(MainWindow window)
    {
        _window = window;
        InitializeComponent();
        Query.TextChanged += (_, _) => Refresh();
        Loaded += (_, _) => { App.Current.Bookmarks.Changed += Refresh; Refresh(); };
        Unloaded += (_, _) => App.Current.Bookmarks.Changed -= Refresh;
    }

    private void Refresh()
    {
        var words = Query.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var rows = App.Current.Bookmarks.Items
            .Where(b => words.All(w => b.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase)
                                       || b.Url.Contains(w, StringComparison.OrdinalIgnoreCase)
                                       || b.Folder.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(b => b.Folder, StringComparer.CurrentCulture).Select(b => new BookmarkRow(b)).ToList();
        Entries.ItemsSource = rows;
        Say(rows.Count > 0 ? "" : words.Length > 0 ? "Нічого не знайдено." : "Натисніть зірочку в адресному рядку, щоб зберегти сторінку, або імпортуйте закладки з іншого браузера.");
    }

    private void Say(string text)
    {
        Note.Text = text;
        Note.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Bookmark? Of(object sender) => ((sender as FrameworkElement)?.DataContext as BookmarkRow)?.Bookmark;

    private void OnListClick(object sender, MouseButtonEventArgs e)
    {
        if (Of(e.OriginalSource) is { } bookmark) _window.OpenUrl(bookmark.Url, Keyboard.Modifiers == ModifierKeys.Control);
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is not ListBoxItem || Entries.SelectedItem is not BookmarkRow row) return;
        if (e.Key == Key.Enter) _window.OpenUrl(row.Bookmark.Url, false);
        else if (e.Key == Key.Delete) App.Current.Bookmarks.Remove(row.Bookmark);
        else return;
        e.Handled = true;
    }

    private void OnEditClick(object sender, RoutedEventArgs e) { if (Of(sender) is { } b) _window.EditBookmark(b); }
    private void OnRemoveClick(object sender, RoutedEventArgs e) { if (Of(sender) is { } b) App.Current.Bookmarks.Remove(b); }

    private void OnImportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Файл закладок (*.html)|*.html;*.htm" };
        if (dialog.ShowDialog(_window) != true) return;
        try
        {
            var found = BookmarkFile.Parse(File.ReadAllText(dialog.FileName));
            var added = App.Current.Bookmarks.Import(found);
            Say(found.Count == 0 ? "У цьому файлі немає закладок." : $"Імпортовано нових закладок: {added}.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Say("Не вдалося прочитати файл."); }
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "Файл закладок (*.html)|*.html", FileName = $"Закладки NEXUS {DateTime.Now:yyyy-MM-dd}.html" };
        if (dialog.ShowDialog(_window) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, BookmarkFile.Write(App.Current.Bookmarks.Items));
            Say("Закладки збережено у файл.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Say("Не вдалося записати файл."); }
    }
}
