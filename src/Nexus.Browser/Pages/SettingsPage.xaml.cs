using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using Nexus.Browser.Browsing;
using Nexus.Browser.Platform;

namespace Nexus.Browser.Pages;

public partial class SettingsPage : UserControl
{
    private sealed record Choice<T>(T Value, string Text)
    {
        public override string ToString() => Text;
    }

    private readonly MainWindow _window;
    private static BrowserSettings Settings => App.Current.Settings;

    public SettingsPage(MainWindow window)
    {
        _window = window;
        InitializeComponent();

        Bind(ThemeBox, Settings.Theme, value => { Settings.Theme = value; Theme.Apply(value); ApplyToEngine(); },
            new(AppTheme.System, "Як у Windows"), new(AppTheme.Light, "Світла"), new(AppTheme.Dark, "Темна"));
        Bind(BookmarksBarBox, Settings.ShowBookmarksBar, _ => _window.ToggleBookmarksBar());

        Bind(StartupBox, Settings.Startup, value => Settings.Startup = value,
            new(StartupMode.NewTab, "Нову вкладку"), new(StartupMode.RestoreSession, "Вкладки з минулого разу"), new(StartupMode.HomePage, "Домашню сторінку"));
        Bind(HomeBox, Settings.HomePage, value => Settings.HomePage = value);

        var engines = SearchEngine.BuiltIn.Select(e => new Choice<string>(e.Id, e.Name)).Append(new(SearchEngine.CustomId, "Інша")).ToArray();
        Bind(SearchBox, Settings.SearchEngineId, value => { Settings.SearchEngineId = value; ShowCustomSearch(); }, engines);
        Bind(CustomSearchBox, Settings.CustomSearchTemplate, value => { Settings.CustomSearchTemplate = value; ShowCustomSearch(); });
        ShowCustomSearch();

        Bind(MemoryBox, Settings.MemorySaver, value => { Settings.MemorySaver = value; ShowNotes(); },
            new(MemorySaver.Off, "Вимкнено"), new(MemorySaver.Balanced, "Збалансована"), new(MemorySaver.Maximum, "Максимальна"));

        ShowFolder();
        Bind(AskBox, Settings.AskWhereToSave, value => Settings.AskWhereToSave = value);
        Bind(NotifyBox, Settings.DownloadNotifications, value => Settings.DownloadNotifications = value);

        Bind(TrackingBox, Settings.Tracking, value => { Settings.Tracking = value; ShowNotes(); ApplyToEngine(); },
            new(TrackingLevel.Off, "Вимкнено"), new(TrackingLevel.Basic, "Базовий"), new(TrackingLevel.Balanced, "Збалансований"), new(TrackingLevel.Strict, "Суворий"));
        Bind(PasswordsBox, Settings.SavePasswords, value => { Settings.SavePasswords = value; ApplyToEngine(); });
        Bind(AutofillBox, Settings.Autofill, value => { Settings.Autofill = value; ApplyToEngine(); });
        ShowNotes();

        PeriodBox.ItemsSource = new Choice<TimeSpan>[]
        {
            new(TimeSpan.FromHours(1), "Остання година"), new(TimeSpan.FromDays(1), "Останній день"),
            new(TimeSpan.FromDays(7), "Останній тиждень"), new(TimeSpan.FromDays(28), "Останні 4 тижні"), new(TimeSpan.MaxValue, "Увесь час"),
        };
        PeriodBox.SelectedIndex = 0;

        var version = Assembly.GetExecutingAssembly().GetName().Version!.ToString(3);
        string engine;
        try { engine = "WebView2 " + CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (WebView2RuntimeNotFoundException) { engine = "WebView2 не встановлено"; }
        About.Text = $"NEXUS Browser {version} · {engine} · .NET {Environment.Version}";
    }

    // ---- Binding: every change is applied and saved at once ---------------------------------

    private static void Bind<T>(ComboBox box, T current, Action<T> changed, params Choice<T>[] choices)
    {
        box.ItemsSource = choices;
        box.SelectedItem = choices.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, current)) ?? choices[0];
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is not Choice<T> choice) return;
            changed(choice.Value);
            App.Current.SaveSettings();
        };
    }

    private static void Bind(CheckBox box, bool current, Action<bool> changed)
    {
        box.IsChecked = current;
        box.Click += (_, _) =>
        {
            changed(box.IsChecked == true);
            App.Current.SaveSettings();
        };
    }

    private static void Bind(TextBox box, string current, Action<string> changed)
    {
        box.Text = current;
        box.TextChanged += (_, _) => changed(box.Text.Trim());
        box.LostKeyboardFocus += (_, _) => App.Current.SaveSettings();
    }

    private void ShowCustomSearch()
    {
        CustomSearch.Visibility = Settings.SearchEngineId == SearchEngine.CustomId ? Visibility.Visible : Visibility.Collapsed;
        CustomSearchNote.Text = Omnibox.IsValidSearchTemplate(Settings.CustomSearchTemplate)
            ? "Замість %s буде підставлено ваш запит."
            : "Вставте адресу сторінки результатів і поставте %s на місце запиту. Поки що шукатиме Google.";
    }

    private void ShowNotes()
    {
        MemoryNote.Text = Settings.MemorySaver switch
        {
            MemorySaver.Off => "Усі вкладки працюють постійно.",
            MemorySaver.Maximum => "Фонова вкладка засинає через хвилину, а через 15 хвилин вивантажується й завантажиться знову, коли ви її відкриєте.",
            _ => "Фонова вкладка засинає через 5 хвилин, а через годину вивантажується. Вкладки зі звуком, завантаженнями та введеним текстом працюють далі.",
        };
        TrackingNote.Text = Settings.Tracking switch
        {
            TrackingLevel.Off => "Сайти можуть стежити за вами без обмежень.",
            TrackingLevel.Basic => "Блокує шкідливі трекери: майнери та збирачі цифрових відбитків.",
            TrackingLevel.Strict => "Блокує більшість трекерів. Деякі сайти можуть працювати неправильно.",
            _ => "Блокує трекери сайтів, які ви не відвідували. Підходить для щоденного користування.",
        };
    }

    private void ShowFolder() =>
        FolderText.Text = Directory.Exists(Settings.DownloadFolder) ? Settings.DownloadFolder : Native.DownloadsFolder();

    /// <summary>Open pages pick the change up immediately; pages opened later read it from the settings.</summary>
    private static void ApplyToEngine()
    {
        foreach (var core in App.Current.BrowserWindows.SelectMany(w => w.Tabs).Select(t => t.Core).OfType<CoreWebView2>())
        {
            try { Engine.Configure(core.Profile); }
            catch (Exception e) when (e is COMException or InvalidOperationException) { App.Log(e); }
        }
    }

    // ---- Actions ----------------------------------------------------------------------------

    private void OnDefaultBrowserClick(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=NEXUS%20Browser") { UseShellExecute = true });

    private void OnFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { InitialDirectory = FolderText.Text, Title = "Папка для завантажень" };
        if (dialog.ShowDialog(_window) != true) return;
        Settings.DownloadFolder = dialog.FolderName;
        App.Current.SaveSettings();
        ShowFolder();
        ApplyToEngine();
    }

    private async void OnClearClick(object sender, RoutedEventArgs e)
    {
        var period = ((Choice<TimeSpan>)PeriodBox.SelectedItem).Value;
        var since = period == TimeSpan.MaxValue ? DateTime.UnixEpoch : DateTime.UtcNow - period;
        CoreWebView2BrowsingDataKinds kinds = 0;
        if (ClearCacheBox.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage;
        if (ClearCookiesBox.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.AllSite;
        if (ClearPasswordsBox.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.PasswordAutosave | CoreWebView2BrowsingDataKinds.GeneralAutofill;
        if (ClearHistoryBox.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory;
        if (kinds == 0) { ClearStatus.Text = "Виберіть, що очистити."; return; }

        ClearButton.IsEnabled = false;
        ClearStatus.Text = "Очищення…";
        try
        {
            if (ClearHistoryBox.IsChecked == true)
            {
                App.Current.History.RemoveSince(since);
                App.Current.ClosedTabs.Clear();
                if (period == TimeSpan.MaxValue) App.Current.Favicons.Clear();
            }
            await _window.WithProfileAsync(profile => profile.ClearBrowsingDataAsync(kinds, since.ToLocalTime(), DateTime.Now));
            ClearStatus.Text = "Готово.";
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or IOException or WebView2RuntimeNotFoundException)
        {
            App.Log(error);
            ClearStatus.Text = "Не вдалося очистити все. Спробуйте ще раз.";
        }
        finally { ClearButton.IsEnabled = true; }
    }

    private async void OnPermissionsClick(object sender, RoutedEventArgs e)
    {
        try { await _window.WithProfileAsync(ShowPermissionsAsync); }
        catch (Exception error) when (error is COMException or InvalidOperationException or WebView2RuntimeNotFoundException)
        {
            App.Log(error);
            PermissionsNote.Text = "Не вдалося прочитати дозволи.";
        }
    }

    private async Task ShowPermissionsAsync(CoreWebView2Profile profile)
    {
        var saved = await profile.GetNonDefaultPermissionSettingsAsync();
        Permissions.Children.Clear();
        PermissionsButton.Content = "Оновити список";
        if (saved.Count == 0) Permissions.Children.Add(new TextBlock { Text = "Збережених дозволів немає.", Margin = new Thickness(2, 6, 0, 0) });
        foreach (var permission in saved)
        {
            var row = new DockPanel { Style = (Style)FindResource("Row") };
            var (kind, origin) = (permission.PermissionKind, permission.PermissionOrigin);
            var reset = new Button { Content = "Скинути" };
            DockPanel.SetDock(reset, Dock.Right);
            reset.Click += async (_, _) =>
            {
                try
                {
                    await _window.WithProfileAsync(p => p.SetPermissionStateAsync(kind, origin, CoreWebView2PermissionState.Default));
                    Permissions.Children.Remove(row);
                }
                catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException) { App.Log(error); }
            };
            row.Children.Add(reset);
            row.Children.Add(new TextBlock
            {
                Text = $"{Omnibox.HostOf(origin)}: {NameOf(kind)} — {(permission.PermissionState == CoreWebView2PermissionState.Allow ? "дозволено" : "заборонено")}",
                Style = (Style)FindResource("RowLabel"),
            });
            Permissions.Children.Add(row);
        }
    }

    private static string NameOf(CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Microphone => "мікрофон",
        CoreWebView2PermissionKind.Camera => "камера",
        CoreWebView2PermissionKind.Geolocation => "розташування",
        CoreWebView2PermissionKind.Notifications => "сповіщення",
        CoreWebView2PermissionKind.ClipboardRead => "буфер обміну",
        CoreWebView2PermissionKind.MultipleAutomaticDownloads => "кілька завантажень поспіль",
        CoreWebView2PermissionKind.FileReadWrite => "зміна файлів",
        CoreWebView2PermissionKind.Autoplay => "автовідтворення",
        _ => kind.ToString(),
    };
}
