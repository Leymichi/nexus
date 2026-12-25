using System.Windows;
using System.Windows.Shell;
using Microsoft.Win32;
using Nexus.Browser.Browsing;
using Nexus.Browser.Platform;

namespace Nexus.Browser;

public partial class App : Application
{
    public const string AppId = "NEXUS.Browser";

    private readonly CommandLine _line;
    private readonly SingleInstance _instance;
    private readonly string _profile;
    private SessionState? _crashed;
    private bool _quitting;

    internal App(string profile, CommandLine line, SingleInstance instance)
    {
        _profile = profile;
        _line = line;
        _instance = instance;
        Settings = JsonStore.Load(PathOf("settings.json"), NexusJson.Default.BrowserSettings);
        History = new HistoryStore(PathOf("history.jsonl"));
        Bookmarks = new BookmarkStore(PathOf("bookmarks.json"));
        Favicons = new FaviconCache(PathOf("Favicons"));
        Downloads = new DownloadManager(PathOf("downloads.json"));
        Engine = new Engine(PathOf("WebView2"));

        DispatcherUnhandledException += (_, e) =>
        {
            Log(e.Exception);
            // One failed click must not take down every open tab.
            e.Handled = MainWindow is { IsLoaded: true };
        };
        TaskScheduler.UnobservedTaskException += (_, e) => Log(e.Exception);
    }

    internal static new App Current => (App)Application.Current;

    internal BrowserSettings Settings { get; }
    internal HistoryStore History { get; }
    internal BookmarkStore Bookmarks { get; }
    internal FaviconCache Favicons { get; }
    internal DownloadManager Downloads { get; }
    internal Engine Engine { get; }
    internal IEnumerable<MainWindow> BrowserWindows => Windows.OfType<MainWindow>();
    internal Stack<SessionTab> ClosedTabs { get; } = new();

    private string PathOf(string name) => Path.Combine(_profile, name);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Theme.Apply(Settings.Theme);
        // Windows raises this when the user switches between light and dark mode.
        SystemEvents.UserPreferenceChanged += OnWindowsPreferenceChanged;

        var previous = JsonStore.Load(PathOf("session.json"), NexusJson.Default.SessionState);
        if (!previous.CleanExit && previous.HasContent) _crashed = previous;

        if (!_line.Private && Settings.Startup == StartupMode.RestoreSession && previous.HasContent)
        {
            foreach (var saved in previous.Windows.Where(w => w.Tabs.Count > 0)) Restore(saved);
            if (_line.Urls.Count > 0) Open(_line);
            _crashed = null;
        }
        else
        {
            Open(_line);
            if (_crashed is not null) BrowserWindows.FirstOrDefault(w => !w.IsPrivate)?.OfferRestore();
        }

        SaveSession();
        _ = _instance.ListenAsync(line => Dispatcher.BeginInvoke(() => Receive(line)));
        Dispatcher.BeginInvoke(() =>
        {
            BuildJumpList();
            Task.Run(History.Preload);
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    internal void RestoreCrashedSession()
    {
        foreach (var saved in _crashed?.Windows.Where(w => w.Tabs.Count > 0) ?? []) Restore(saved);
        _crashed = null;
    }

    private void Restore(SessionWindow saved)
    {
        var window = new MainWindow(isPrivate: false);
        window.RestoreTabs(saved);
        window.Show();
    }

    private void Receive(CommandLine line)
    {
        if (_quitting) return;
        if (line.Quit) Quit();
        else Open(line);
    }

    private void Open(CommandLine line)
    {
        var window = line.NewWindow ? null : BrowserWindows.LastOrDefault(w => w.IsPrivate == line.Private && w.IsActive)
                                             ?? BrowserWindows.LastOrDefault(w => w.IsPrivate == line.Private);
        if (window is null) window = NewWindow(line.Private, line.Urls);
        else if (line.Urls.Count == 0) window.NewTab();
        else foreach (var url in line.Urls) window.OpenTyped(url);
        window.BringToFront();
    }

    internal MainWindow NewWindow(bool isPrivate, IReadOnlyList<string>? urls = null)
    {
        var window = new MainWindow(isPrivate);
        if (urls is { Count: > 0 }) foreach (var url in urls) window.OpenTyped(url);
        else window.OpenStartPage();
        window.Show();
        return window;
    }

    internal void Quit()
    {
        _quitting = true;
        SaveSession(cleanExit: true);
        foreach (var window in BrowserWindows.ToList()) window.CloseWithoutAsking();
        Shutdown();
    }

    internal void SaveSettings()
    {
        try { JsonStore.Save(PathOf("settings.json"), Settings, NexusJson.Default.BrowserSettings); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log(e); }
    }

    internal void SaveSession(bool cleanExit = false)
    {
        if (_quitting && !cleanExit) return;
        var windows = BrowserWindows.Where(w => !w.IsPrivate && w.HasTabs).Select(w => w.Snapshot()).ToList();
        // While a crashed session waits for the user's answer it must not be overwritten by an empty one.
        if (_crashed is not null && !cleanExit && !windows.Any(w => w.Tabs.Any(t => t.Url != InternalPages.NewTab))) windows = _crashed.Windows;
        try
        {
            JsonStore.Save(PathOf("session.json"), new SessionState { CleanExit = cleanExit, Windows = windows }, NexusJson.Default.SessionState);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log(e); }
    }

    /// <summary>Called before the last window goes away, while its tabs can still be saved.</summary>
    internal void OnWindowClosing(MainWindow window)
    {
        if (_quitting || BrowserWindows.Any(w => w != window && !w.IsPrivate)) return;
        if (!window.IsPrivate) SaveSession(cleanExit: true);
        if (BrowserWindows.All(w => w == window)) _quitting = true;
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        SaveSession(cleanExit: true);
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnWindowsPreferenceChanged;
        Downloads.Save();
        Toasts.Clear();
        base.OnExit(e);
    }

    private void OnWindowsPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General && Settings.Theme == AppTheme.System)
            Dispatcher.BeginInvoke(() => Theme.Apply(AppTheme.System));
    }

    private static void BuildJumpList()
    {
        var exe = Environment.ProcessPath!;
        var list = new JumpList { ShowFrequentCategory = false, ShowRecentCategory = false };
        list.JumpItems.Add(new JumpTask { Title = "Нове вікно", Arguments = "--new-window", ApplicationPath = exe, IconResourcePath = exe });
        list.JumpItems.Add(new JumpTask { Title = "Нове приватне вікно", Arguments = "--private --new-window", ApplicationPath = exe, IconResourcePath = exe });
        JumpList.SetJumpList(Current, list);
        list.Apply();
    }

    internal static void Log(Exception e)
    {
        try
        {
            var path = Current.PathOf("errors.log");
            Directory.CreateDirectory(Current._profile);
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:s} {e}\n\n");
        }
        catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }
    }
}
