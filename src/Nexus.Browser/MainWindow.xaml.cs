using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Nexus.Browser.Browsing;
using Nexus.Browser.Pages;
using Nexus.Browser.Platform;

namespace Nexus.Browser;

/// <summary>Tabs, navigation and menus. Window behaviour and shortcuts are in MainWindow.Chrome.cs.</summary>
public partial class MainWindow : Window
{
    private readonly DispatcherTimer _restTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer _saveTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private BrowserTab? _selected;
    private ContextMenu? _menu;
    private bool _closeWithoutAsking;

    public MainWindow(bool isPrivate)
    {
        IsPrivate = isPrivate;
        InitializeComponent();
        if (isPrivate)
        {
            PrivateBadge.Visibility = Visibility.Visible;
            Title = "NEXUS Browser — приватне вікно";
        }
        TabList.ItemsSource = Tabs;
        InitializeChrome();
        InitializeAddressBar();
        InitializeFind();
        InitializeTabDragging();

        _restTimer.Tick += OnRestTick;
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); App.Current.SaveSession(); };
        Tabs.CollectionChanged += (_, _) => { _restTimer.IsEnabled = Tabs.Count > 1; QueueSave(); };
        App.Current.Bookmarks.Changed += OnBookmarksChanged;
        App.Current.Downloads.Changed += OnDownloadsChanged;
        RebuildBookmarksBar();
    }

    internal bool IsPrivate { get; }
    internal ObservableCollection<BrowserTab> Tabs { get; } = [];
    internal bool HasTabs => Tabs.Count > 0;
    internal BrowserTab? Selected => _selected;

    // ---- Tabs -------------------------------------------------------------------------------

    internal BrowserTab AddTab(string url, bool background = false, BrowserTab? opener = null, bool loadedByOpener = false)
    {
        var tab = new BrowserTab(this, url) { Opener = opener, LoadedByOpener = loadedByOpener };
        // Next to the page it came from, after the tabs that page has already opened.
        var index = Tabs.Count;
        if (opener is not null && Tabs.IndexOf(opener) is var from and >= 0)
        {
            index = Math.Max(from + 1, Tabs.TakeWhile(t => t.IsPinned).Count());
            while (index < Tabs.Count && Tabs[index].Opener == opener) index++;
        }
        Tabs.Insert(index, tab);
        if (!background) Select(tab);
        else if (tab.NeedsLoading) tab.Navigate(new OmniboxResult(url, false));
        return tab;
    }

    internal void NewTab()
    {
        AddTab(InternalPages.NewTab); // Selecting an empty tab puts the cursor into the address bar.
    }

    internal void OpenStartPage()
    {
        var home = App.Current.Settings.HomePage;
        if (!IsPrivate && App.Current.Settings.Startup == StartupMode.HomePage && home.Length > 0) OpenTyped(home);
        else NewTab();
    }

    internal void OpenTyped(string text)
    {
        var tab = _selected is { Url: InternalPages.NewTab } blank ? blank : AddTab(InternalPages.NewTab);
        tab.Navigate(Resolve(text));
    }

    internal void OpenUrl(string url, bool background, BrowserTab? opener = null) => AddTab(url, background, opener);

    /// <summary>Settings, history and similar pages are opened once and then reused.</summary>
    internal void OpenInternal(string page)
    {
        var tab = Tabs.FirstOrDefault(t => t.Url == page);
        if (tab is not null) Select(tab);
        else if (_selected is { Url: InternalPages.NewTab, Draft: null }) _selected.Navigate(new OmniboxResult(page, false));
        else AddTab(page);
    }

    internal static OmniboxResult Resolve(string text) => Omnibox.Resolve(text, App.Current.Settings.SearchTemplate);

    internal void Select(BrowserTab tab)
    {
        if (_selected == tab || !Tabs.Contains(tab)) return;
        CloseOverlays();
        if (_pageFullScreen) LeaveFullScreen();
        HideFind();
        if (_selected is { } previous)
        {
            previous.IsSelected = false;
            previous.SetShown(false);
            previous.PropertyChanged -= OnSelectedTabChanged;
        }
        _selected = tab;
        tab.IsSelected = true;
        tab.PropertyChanged += OnSelectedTabChanged;
        TabList.SelectedItem = tab;
        if (tab.NeedsLoading) tab.Navigate(new OmniboxResult(tab.Url, false));
        ShowContent(tab);
        ShowNotice();
        Refresh();
        QueueSave();
        if (tab.Url == InternalPages.NewTab) FocusAddress(onlyIfBlank: true);
        else FocusPage();
    }

    internal void SelectNext(int step)
    {
        if (_selected is null || Tabs.Count < 2) return;
        Select(Tabs[(Tabs.IndexOf(_selected) + step + Tabs.Count) % Tabs.Count]);
    }

    internal void CloseTab(BrowserTab tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;
        if (Tabs.Count == 1)
        {
            Close();
            return;
        }
        if (!IsPrivate && tab.Url != InternalPages.NewTab)
            App.Current.ClosedTabs.Push(new SessionTab { Url = tab.Url, Title = tab.Title, Pinned = tab.IsPinned });
        if (tab == _selected)
            Select(tab.Opener is { } opener && Tabs.Contains(opener) ? opener : Tabs[index + 1 < Tabs.Count ? index + 1 : index - 1]);
        Tabs.Remove(tab);
        tab.Close();
    }

    internal void ReopenClosedTab()
    {
        if (!IsPrivate && App.Current.ClosedTabs.TryPop(out var closed)) AddTab(closed.Url);
    }

    private void SetPinned(BrowserTab tab, bool pinned)
    {
        tab.IsPinned = pinned;
        var target = Tabs.Count(t => t.IsPinned && t != tab);
        Tabs.Move(Tabs.IndexOf(tab), target);
        TabList.SelectedItem = _selected;
    }

    internal void RestoreTabs(SessionWindow saved)
    {
        foreach (var item in saved.Tabs)
        {
            var tab = new BrowserTab(this, item.Url, item.Title) { IsPinned = item.Pinned };
            // Pages load when they are looked at, so thirty restored tabs cost as much as one.
            if (!tab.IsInternal) tab.MarkUnloaded();
            Tabs.Add(tab);
        }
        Select(Tabs[Math.Clamp(saved.Selected, 0, Tabs.Count - 1)]);
    }

    internal SessionWindow Snapshot() => new()
    {
        Tabs = Tabs.Select(t => new SessionTab { Url = t.Url, Title = t.Title, Pinned = t.IsPinned }).ToList(),
        Selected = _selected is null ? 0 : Tabs.IndexOf(_selected),
    };

    internal void OfferRestore()
    {
        if (_selected is { } tab)
            tab.Notice = new TabNotice("Минулого разу браузер закрився несподівано.", "Відновити вкладки", App.Current.RestoreCrashedSession);
    }

    private void QueueSave()
    {
        if (IsPrivate) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private async void OnRestTick(object? sender, EventArgs e)
    {
        var load = Native.MemoryLoad();
        foreach (var tab in Tabs.ToList()) await tab.RestAsync(App.Current.Settings.MemorySaver, load);
    }

    // ---- Content ----------------------------------------------------------------------------

    internal void Host(WebView2 view)
    {
        view.GotFocus += OnPageGotFocus;
        PageHost.Children.Add(view);
    }

    internal void Unhost(WebView2 view)
    {
        view.GotFocus -= OnPageGotFocus;
        PageHost.Children.Remove(view);
    }

    // Clicks inside a page belong to another process and never reach WPF, so menus are closed here.
    private void OnPageGotFocus(object sender, RoutedEventArgs e) => CloseOverlays();

    internal void ShowContent(BrowserTab tab)
    {
        if (tab != _selected) return;
        foreach (var page in PageHost.Children.OfType<UserControl>().ToList()) PageHost.Children.Remove(page);
        if (tab.View is null && tab.IsInternal)
        {
            tab.Page ??= tab.Url switch
            {
                InternalPages.Settings => new SettingsPage(this),
                InternalPages.History => new HistoryPage(this),
                InternalPages.Bookmarks => new BookmarksPage(this),
                InternalPages.Downloads => new DownloadsPage(),
                _ => new NewTabPage(this),
            };
            PageHost.Children.Add(tab.Page);
        }
        tab.SetShown(WindowState != WindowState.Minimized);
    }

    /// <summary>Gives a page opened from the address bar the focus, unless the user is typing again.</summary>
    internal void OnViewReady(BrowserTab tab)
    {
        if (tab == _selected && tab.Draft is null) FocusPage();
    }

    private void FocusPage()
    {
        if (_selected?.View is { } view) view.Focus();
        else _selected?.Page?.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    /// <summary>Runs an action on the web profile, starting the engine for it if no page is open.</summary>
    internal async Task WithProfileAsync(Func<CoreWebView2Profile, Task> action)
    {
        if (App.Current.BrowserWindows.Where(w => !w.IsPrivate).SelectMany(w => w.Tabs)
                .FirstOrDefault(t => t.Core is { IsSuspended: false })?.Core is { } open)
        {
            await action(open.Profile);
            return;
        }
        using var view = new WebView2 { Visibility = Visibility.Hidden };
        PageHost.Children.Add(view);
        try
        {
            await view.EnsureCoreWebView2Async(await App.Current.Engine.GetAsync());
            await action(view.CoreWebView2.Profile);
        }
        finally { PageHost.Children.Remove(view); }
    }

    // ---- Toolbar state ----------------------------------------------------------------------

    internal void OnTabChanged(BrowserTab tab)
    {
        QueueSave();
        if (tab == _selected) Refresh();
    }

    private void OnSelectedTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BrowserTab.Notice)) ShowNotice();
        if (e.PropertyName == nameof(BrowserTab.Title)) Refresh();
    }

    private void Refresh()
    {
        if (_selected is not { } tab) return;
        Title = $"{tab.Title} — NEXUS{(IsPrivate ? " (приватне вікно)" : "")}";
        BackButton.IsEnabled = tab.CanGoBack;
        ForwardButton.IsEnabled = tab.CanGoForward;
        ReloadButton.Content = tab.IsLoading ? "\uE711" : "\uE72C";
        ReloadButton.IsEnabled = !tab.IsInternal || tab.IsLoading;
        AutomationProperties(ReloadButton, tab.IsLoading ? "Зупинити" : "Оновити");

        if (!Address.IsKeyboardFocused) ShowAddress();
        var (icon, warn) = tab.Security switch
        {
            PageSecurity.Secure => ("\uE72E", false),
            PageSecurity.NotSecure => ("\uE7BA", true),
            _ => (tab.IsInternal ? "\uE721" : "\uE774", false),
        };
        SecurityIcon.Text = icon;
        SecurityIcon.SetResourceReference(ForegroundProperty, warn ? "Warning" : "Muted");
        SecurityText.Visibility = warn ? Visibility.Visible : Visibility.Collapsed;

        var canBookmark = Omnibox.HostOf(tab.Url).Length > 0;
        var isBookmarked = canBookmark && App.Current.Bookmarks.Find(tab.Url) is not null;
        StarButton.Visibility = canBookmark ? Visibility.Visible : Visibility.Collapsed;
        StarButton.Content = isBookmarked ? "\uE735" : "\uE734";
        StarButton.SetResourceReference(ForegroundProperty, isBookmarked ? "Accent" : "Text");
        AutomationProperties(StarButton, isBookmarked ? "Змінити закладку" : "Додати до закладок");

        var zoom = (int)Math.Round(tab.Zoom * 100);
        ZoomButton.Visibility = zoom == 100 ? Visibility.Collapsed : Visibility.Visible;
        ZoomButton.Content = $"{zoom}%";
    }

    private static void AutomationProperties(Button button, string name)
    {
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        button.ToolTip = name;
    }

    private void ShowNotice()
    {
        var notice = _selected?.Notice;
        NoticeBar.Visibility = notice is null ? Visibility.Collapsed : Visibility.Visible;
        if (notice is null) return;
        NoticeText.Text = notice.Text;
        NoticeButton.Content = notice.Action;
        NoticeButton.Visibility = notice.Action is null ? Visibility.Collapsed : Visibility.Visible;
        NoticeSecond.Content = notice.SecondAction;
        NoticeSecond.Visibility = notice.SecondAction is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnNoticeActionClick(object sender, RoutedEventArgs e) => _selected?.AnswerNotice(_selected.Notice?.Run);
    private void OnNoticeSecondClick(object sender, RoutedEventArgs e) => _selected?.AnswerNotice(_selected.Notice?.RunSecond);

    private void OnNoticeCloseClick(object sender, RoutedEventArgs e)
    {
        if (_selected is { } tab) tab.Notice = null;
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => _selected?.GoBack();
    private void OnForwardClick(object sender, RoutedEventArgs e) => _selected?.GoForward();
    private void OnReloadClick(object sender, RoutedEventArgs e) => ReloadOrStop();
    private void OnHomeClick(object sender, RoutedEventArgs e) => GoHome();
    private void OnNewTabClick(object sender, RoutedEventArgs e) => NewTab();
    private void OnZoomResetClick(object sender, RoutedEventArgs e) => _selected?.SetZoom(1);

    private void ReloadOrStop()
    {
        if (_selected is { IsLoading: true }) _selected.StopLoading();
        else _selected?.Reload();
    }

    private void GoHome()
    {
        var home = App.Current.Settings.HomePage;
        if (_selected is null) return;
        if (home.Length > 0) _selected.Navigate(Resolve(home));
        else if (_selected.Url != InternalPages.NewTab) NewTab();
    }

    private void OnSecurityClick(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } tab || Omnibox.HostOf(tab.Url) is not { Length: > 0 } host) { FocusAddress(); return; }
        var secure = tab.Security == PageSecurity.Secure;
        var menu = NewMenu();
        menu.Items.Add(new MenuItem { Header = host, IsEnabled = false });
        menu.Items.Add(new MenuItem { Header = secure ? "З'єднання зашифроване" : "З'єднання не зашифроване: не вводьте паролі", IsEnabled = false });
        menu.Items.Add(new Separator());
        Add(menu, "Дозволи сайтів", "", () => OpenInternal(InternalPages.Settings));
        Open(menu, SecurityButton);
    }

    // ---- Menus ------------------------------------------------------------------------------

    internal ContextMenu NewMenu()
    {
        var menu = new ContextMenu();
        // Menus live in their own window and would otherwise ignore the dark colours of a private window.
        if (IsPrivate) menu.Resources.MergedDictionaries.Add(Theme.Load(true));
        return menu;
    }

    internal static MenuItem Add(ItemsControl menu, string header, string keys, Action run, bool enabled = true, bool isChecked = false)
    {
        var item = new MenuItem { Header = header, InputGestureText = keys, IsEnabled = enabled, IsChecked = isChecked };
        item.Click += (_, _) => run();
        menu.Items.Add(item);
        return item;
    }

    internal void Open(ContextMenu menu, UIElement? target)
    {
        CloseOverlays();
        _menu = menu;
        menu.PlacementTarget = target ?? this;
        menu.Placement = target is null ? System.Windows.Controls.Primitives.PlacementMode.MousePoint : System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void CloseOverlays()
    {
        if (_menu is not null) _menu.IsOpen = false;
        DownloadsPopup.IsOpen = false;
        Suggestions.IsOpen = false;
    }

    private void OnMenuClick(object sender, RoutedEventArgs e)
    {
        var tab = _selected;
        var web = tab?.Core is not null;
        var menu = NewMenu();
        Add(menu, "Нова вкладка", "Ctrl+T", NewTab);
        Add(menu, "Нове вікно", "Ctrl+N", () => App.Current.NewWindow(false));
        Add(menu, "Нове приватне вікно", "Ctrl+Shift+N", () => App.Current.NewWindow(true));
        Add(menu, "Відновити закриту вкладку", "Ctrl+Shift+T", ReopenClosedTab, !IsPrivate && App.Current.ClosedTabs.Count > 0);
        menu.Items.Add(new Separator());
        Add(menu, "Історія", "Ctrl+H", () => OpenInternal(InternalPages.History));
        Add(menu, "Закладки", "Ctrl+Shift+O", () => OpenInternal(InternalPages.Bookmarks));
        Add(menu, "Завантаження", "Ctrl+J", () => OpenInternal(InternalPages.Downloads));
        Add(menu, "Панель закладок", "Ctrl+Shift+B", ToggleBookmarksBar, isChecked: App.Current.Settings.ShowBookmarksBar);
        menu.Items.Add(new Separator());
        Add(menu, "Збільшити масштаб", "Ctrl++", () => tab?.SetZoom(tab.Zoom + 0.1), web);
        Add(menu, "Зменшити масштаб", "Ctrl+−", () => tab?.SetZoom(tab.Zoom - 0.1), web);
        Add(menu, "На весь екран", "F11", ToggleFullScreen);
        menu.Items.Add(new Separator());
        Add(menu, "Знайти на сторінці", "Ctrl+F", ShowFind, web);
        Add(menu, "Друк", "Ctrl+P", Print, web);
        Add(menu, "Зберегти сторінку", "Ctrl+S", SavePage, web);
        Add(menu, "Інструменти розробника", "F12", () => tab?.Core?.OpenDevToolsWindow(), web);
        Add(menu, "Диспетчер завдань браузера", "", () => tab?.Core?.OpenTaskManagerWindow(), web);
        menu.Items.Add(new Separator());
        Add(menu, "Налаштування", "", () => OpenInternal(InternalPages.Settings));
        Add(menu, "Вийти", "", ExitBrowser);
        Open(menu, MenuButton);
    }

    private void ExitBrowser()
    {
        if (ConfirmLosingDownloads()) App.Current.Quit();
    }

    private void Print() => _selected?.Core?.ShowPrintUI();

    private async void SavePage()
    {
        try { if (_selected?.Core is { } core) await core.ShowSaveAsUIAsync(); }
        catch (System.Runtime.InteropServices.COMException error) { App.Log(error); }
    }

    private void ShowTabMenu(BrowserTab tab)
    {
        var menu = NewMenu();
        Add(menu, "Нова вкладка поруч", "", () => AddTab(InternalPages.NewTab, opener: tab));
        Add(menu, "Оновити", "Ctrl+R", () => tab.Reload(), !tab.IsInternal);
        Add(menu, "Дублювати", "", () => AddTab(tab.Url, opener: tab));
        Add(menu, tab.IsPinned ? "Відкріпити" : "Закріпити", "", () => SetPinned(tab, !tab.IsPinned));
        Add(menu, tab.IsMuted ? "Увімкнути звук" : "Вимкнути звук", "", tab.ToggleMute, tab.Core is not null);
        Add(menu, "Вивантажити з пам'яті", "", tab.Discard, tab.View is not null && tab != _selected);
        menu.Items.Add(new Separator());
        Add(menu, "Закрити", "Ctrl+W", () => CloseTab(tab));
        Add(menu, "Закрити інші вкладки", "", () => CloseTabs(Tabs.Where(t => t != tab && !t.IsPinned)), Tabs.Count > 1);
        Add(menu, "Закрити вкладки праворуч", "", () => CloseTabs(Tabs.Skip(Tabs.IndexOf(tab) + 1)), Tabs.IndexOf(tab) < Tabs.Count - 1);
        Add(menu, "Відновити закриту вкладку", "Ctrl+Shift+T", ReopenClosedTab, !IsPrivate && App.Current.ClosedTabs.Count > 0);
        Open(menu, null);
    }

    private void CloseTabs(IEnumerable<BrowserTab> tabs)
    {
        foreach (var tab in tabs.ToList()) CloseTab(tab);
    }

    // ---- Bookmarks --------------------------------------------------------------------------

    private void OnBookmarksChanged()
    {
        RebuildBookmarksBar();
        Refresh();
    }

    internal void ToggleBookmarksBar()
    {
        App.Current.Settings.ShowBookmarksBar = !App.Current.Settings.ShowBookmarksBar;
        App.Current.SaveSettings();
        foreach (var window in App.Current.BrowserWindows) window.RebuildBookmarksBar();
    }

    internal void RebuildBookmarksBar()
    {
        var bookmarks = App.Current.Bookmarks;
        var visible = App.Current.Settings.ShowBookmarksBar && bookmarks.Items.Count > 0 && !_fullScreen;
        BookmarksBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        BookmarkItems.Children.Clear();
        if (!visible) return;

        foreach (var folder in bookmarks.Folders.Take(40))
        {
            var button = BarButton(folder, null, "\uE8B7");
            button.Click += (_, _) => Open(FolderMenu(folder), button);
            BookmarkItems.Children.Add(button);
        }
        foreach (var bookmark in bookmarks.Items.Where(b => b.Folder.Length == 0).Take(60))
        {
            var button = BarButton(bookmark.Title, App.Current.Favicons.Get(bookmark.Url), "\uE774");
            button.ToolTip = $"{bookmark.Title}\n{bookmark.Url}";
            button.Click += (_, _) => OpenBookmark(bookmark, Keyboard.Modifiers == ModifierKeys.Control);
            button.PreviewMouseDown += (_, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle) OpenBookmark(bookmark, true);
            };
            button.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                var menu = NewMenu();
                Add(menu, "Відкрити в новій вкладці", "", () => OpenBookmark(bookmark, true));
                Add(menu, "Змінити", "", () => EditBookmark(bookmark));
                Add(menu, "Видалити", "", () => bookmarks.Remove(bookmark));
                Open(menu, null);
            };
            BookmarkItems.Children.Add(button);
        }
    }

    private Button BarButton(string text, System.Windows.Media.ImageSource? icon, string glyph)
    {
        UIElement picture = icon is null
            ? new TextBlock { Text = glyph, FontFamily = (System.Windows.Media.FontFamily)FindResource("Icons"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center }
            : new Image { Source = icon, Width = 16, Height = 16 };
        var label = new TextBlock { Text = text, Margin = new Thickness(7, 0, 0, 0), MaxWidth = 150, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Children = { picture, label } };
        var button = new Button { Style = (Style)FindResource("BaseButton"), Content = panel, Padding = new Thickness(8, 0, 8, 0), Height = 26, FontSize = 12.5 };
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        return button;
    }

    private ContextMenu FolderMenu(string folder)
    {
        var menu = NewMenu();
        menu.MaxHeight = 600;
        foreach (var bookmark in App.Current.Bookmarks.Items.Where(b => b.Folder == folder))
            AddBookmark(menu, bookmark);
        return menu;
    }

    private void AddBookmark(ContextMenu menu, Bookmark bookmark)
    {
        var title = bookmark.Title.Length > 60 ? bookmark.Title[..60] + "…" : bookmark.Title;
        var item = Add(menu, title, "", () => OpenBookmark(bookmark, Keyboard.Modifiers == ModifierKeys.Control));
        if (App.Current.Favicons.Get(bookmark.Url) is { } icon) item.Icon = new Image { Source = icon, Width = 16, Height = 16 };
    }

    private void OnMoreBookmarksClick(object sender, RoutedEventArgs e)
    {
        var menu = NewMenu();
        menu.MaxHeight = 600;
        foreach (var bookmark in App.Current.Bookmarks.Items.Where(b => b.Folder.Length == 0).Take(100)) AddBookmark(menu, bookmark);
        menu.Items.Add(new Separator());
        Add(menu, "Керувати закладками", "Ctrl+Shift+O", () => OpenInternal(InternalPages.Bookmarks));
        Open(menu, MoreBookmarks);
    }

    private void OpenBookmark(Bookmark bookmark, bool newTab)
    {
        if (newTab || _selected is null) OpenUrl(bookmark.Url, background: newTab);
        else _selected.Navigate(new OmniboxResult(bookmark.Url, false));
    }

    private void OnStarClick(object sender, RoutedEventArgs e) => BookmarkCurrent();

    private void BookmarkCurrent()
    {
        if (_selected is not { } tab || Omnibox.HostOf(tab.Url).Length == 0) return;
        var isNew = App.Current.Bookmarks.Find(tab.Url) is null;
        var bookmark = App.Current.Bookmarks.Add(tab.Url, tab.Title);
        if (!isNew) EditBookmark(bookmark);
    }

    internal void EditBookmark(Bookmark bookmark) => new BookmarkDialog(this, bookmark).ShowDialog();

    // ---- Downloads --------------------------------------------------------------------------

    internal void OnDownloadStarted()
    {
        if (!_fullScreen && _selected?.Url != InternalPages.Downloads) ShowDownloads();
    }

    private void ShowDownloads()
    {
        var recent = App.Current.Downloads.Items.Take(5).ToList();
        RecentDownloads.ItemsSource = recent;
        NoDownloads.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadsPopup.IsOpen = true;
        // Taking focus from the page lets a click back into it close the list.
        AllDownloads.Focus();
    }

    private void OnDownloadsClick(object sender, RoutedEventArgs e)
    {
        CloseOverlays();
        ShowDownloads();
    }

    private void OnDownloadsChanged()
    {
        var downloads = App.Current.Downloads;
        var active = downloads.ActiveCount > 0;
        DownloadsButton.SetResourceReference(ForegroundProperty, active ? "Accent" : "Text");
        Taskbar.ProgressState = !active ? System.Windows.Shell.TaskbarItemProgressState.None
            : downloads.Progress is null ? System.Windows.Shell.TaskbarItemProgressState.Indeterminate
            : System.Windows.Shell.TaskbarItemProgressState.Normal;
        Taskbar.ProgressValue = downloads.Progress ?? 0;
    }

    private void OnAllDownloadsClick(object sender, RoutedEventArgs e)
    {
        DownloadsPopup.IsOpen = false;
        OpenInternal(InternalPages.Downloads);
    }

    private static DownloadItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as DownloadItem;
    private void OnDownloadCancel(object sender, RoutedEventArgs e) => ItemOf(sender)?.Cancel();
    private void OnDownloadFolder(object sender, RoutedEventArgs e) => ItemOf(sender)?.ShowInFolder();
    private void OnDownloadOpen(object sender, MouseButtonEventArgs e)
    {
        if (RecentDownloads.SelectedItem is DownloadItem { IsCompleted: true } item) item.Open();
    }

    // ---- Closing ----------------------------------------------------------------------------

    internal void CloseWithoutAsking()
    {
        _closeWithoutAsking = true;
        Close();
    }

    private bool ConfirmLosingDownloads() =>
        App.Current.Downloads.ActiveCount == 0
        || MessageBox.Show(this, "Файли ще завантажуються. Якщо закрити браузер, завантаження буде скасовано.", "NEXUS Browser",
            MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        // Downloads stop with the window they run in.
        if (e.Cancel || (!_closeWithoutAsking && !ConfirmLosingDownloads())) { e.Cancel = true; return; }
        SavePlacement();
        App.Current.OnWindowClosing(this);
    }

    protected override void OnClosed(EventArgs e)
    {
        _restTimer.Stop();
        _saveTimer.Stop();
        App.Current.Bookmarks.Changed -= OnBookmarksChanged;
        App.Current.Downloads.Changed -= OnDownloadsChanged;
        Theme.Changed -= OnThemeChanged;
        foreach (var tab in Tabs.ToList()) tab.Close();
        base.OnClosed(e);
        App.Current.SaveSession();
    }
}
