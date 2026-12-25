using System.Windows;
using System.Windows.Interop;
using Nexus.Browser.Platform;

namespace Nexus.Browser.Pages;

public partial class BookmarkDialog : Window
{
    private readonly Bookmark _bookmark;

    public BookmarkDialog(MainWindow owner, Bookmark bookmark)
    {
        _bookmark = bookmark;
        InitializeComponent();
        Owner = owner;
        if (owner.IsPrivate) Resources.MergedDictionaries.Add(Theme.Load(true));
        SourceInitialized += (_, _) => Native.SetDarkFrame(new WindowInteropHelper(this).Handle, owner.IsPrivate || Theme.IsDark);
        NameBox.Text = bookmark.Title;
        UrlBox.Text = bookmark.Url;
        FolderBox.ItemsSource = App.Current.Bookmarks.Folders.ToList();
        FolderBox.Text = bookmark.Folder;
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (UrlBox.Text.Trim().Length == 0) { UrlBox.Focus(); return; }
        _bookmark.Url = Omnibox.Resolve(UrlBox.Text, App.Current.Settings.SearchTemplate).Url;
        _bookmark.Title = NameBox.Text.Trim().Length > 0 ? NameBox.Text.Trim() : _bookmark.Url;
        _bookmark.Folder = FolderBox.Text.Trim();
        App.Current.Bookmarks.Save();
        DialogResult = true;
    }

    private void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        App.Current.Bookmarks.Remove(_bookmark);
        DialogResult = true;
    }
}
