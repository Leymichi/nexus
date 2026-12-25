using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using Nexus.Browser.Platform;

namespace Nexus.Browser.Browsing;

public enum PageSecurity { None, Secure, NotSecure }

/// <summary>A message shown above the page, with up to two buttons.</summary>
/// <param name="Dismissed">Runs if the message goes away without a button being pressed.</param>
public sealed record TabNotice(string Text, string? Action = null, Action? Run = null,
    string? SecondAction = null, Action? RunSecond = null, Action? Dismissed = null);

/// <summary>
/// One tab. It shows either a built-in page, which costs no browser process at all,
/// or a WebView2 that is created on first use and can be suspended or unloaded when idle.
/// </summary>
public sealed class BrowserTab : Observable
{
    /// <summary>Sites whose certificate the user chose to accept anyway; they never get the lock icon.</summary>
    private static readonly HashSet<string> BadCertificates = [];

    // Two things only the page can tell. A middle click is reported before the page asks for a new
    // window, so that tab opens in the background. Shortcuts that web apps also use, such as Ctrl+F
    // in a document editor, are reported only if the page has not used the key itself; the inner
    // listener is added late so that it runs after all of the page's own.
    private const string PageScript = """
        (() => {
          const send = m => window.chrome?.webview?.postMessage(m);
          addEventListener('mousedown', e => { if (e.button === 1) send('nexus:middle'); }, true);
          if (window !== top) return;
          addEventListener('keydown', () => addEventListener('keydown', e => {
            if (!e.isTrusted || e.defaultPrevented || !e.ctrlKey || e.altKey) return;
            const key = String.fromCharCode(e.keyCode); // The same on a Ukrainian and an English layout.
            if (!'DFGHJOPS'.includes(key)) return;
            e.preventDefault();
            send('nexus:key:' + key);
          }, { once: true }), true);
        })()
        """;
    private const string UnsavedInputScript =
        "[...document.querySelectorAll('input:not([type=hidden]):not([type=checkbox]):not([type=radio]),textarea')].some(e=>e.value!==e.defaultValue)||!!document.querySelector('[contenteditable=true]:focus')";

    private readonly MainWindow _window;
    private WebView2? _view;
    private Task<bool>? _starting;
    private string _url;
    private string _title;
    private ImageSource? _icon;
    private bool _isLoading, _isPinned, _isAudible, _isMuted, _isResting, _isSelected, _closed;
    private bool _hasUnsavedInput, _committed, _isShown;
    private string? _httpFallback;
    private int _downloads;
    private DateTime _middleClick;
    private TabRest _rest;
    private TabNotice? _notice;

    internal BrowserTab(MainWindow window, string url, string title = "")
    {
        _window = window;
        _url = url;
        _title = title.Length > 0 ? title : InternalPages.IsInternal(url) ? InternalPages.TitleOf(url) : url;
        _icon = App.Current.Favicons.Get(url);
    }

    public string Url { get => _url; private set => Set(ref _url, value); }
    public string Title { get => _title; private set => Set(ref _title, value); }
    public ImageSource? Icon { get => _icon; private set => Set(ref _icon, value); }
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }
    public bool IsPinned { get => _isPinned; set => Set(ref _isPinned, value); }
    public bool IsAudible { get => _isAudible; private set => Set(ref _isAudible, value); }
    public bool IsMuted { get => _isMuted; private set => Set(ref _isMuted, value); }
    /// <summary>Suspended or unloaded; drawn dimmed on the tab strip.</summary>
    public bool IsResting { get => _isResting; private set => Set(ref _isResting, value); }
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    public TabNotice? Notice
    {
        get => _notice;
        internal set
        {
            var previous = _notice;
            if (Set(ref _notice, value)) previous?.Dismissed?.Invoke();
        }
    }

    /// <summary>Closes the notice because the user pressed one of its buttons.</summary>
    internal void AnswerNotice(Action? run)
    {
        _notice = null;
        Raise(nameof(Notice));
        run?.Invoke();
    }

    /// <summary>Text the user has typed into the address bar but not opened yet.</summary>
    internal string? Draft { get; set; }
    internal WebView2? View => _view;
    internal CoreWebView2? Core => _view?.CoreWebView2;
    internal FrameworkElement? Page { get; set; }
    internal bool IsInternal => InternalPages.IsInternal(Url);
    internal bool CanGoBack => Core?.CanGoBack ?? false;
    internal bool CanGoForward => Core?.CanGoForward ?? false;
    internal double Zoom => _view?.ZoomFactor ?? 1;
    internal DateTime LastShown { get; private set; } = DateTime.UtcNow;
    internal BrowserTab? Opener { get; init; }
    /// <summary>The page that asked for this tab will fill it, so it must not load its address itself.</summary>
    internal bool LoadedByOpener { get; init; }
    internal bool NeedsLoading => _view is null && _starting is null && !IsInternal && !(LoadedByOpener && !_committed);

    internal PageSecurity Security
    {
        get
        {
            if (Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return BadCertificates.Contains(Omnibox.HostOf(Url)) ? PageSecurity.NotSecure : PageSecurity.Secure;
            return Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? PageSecurity.NotSecure : PageSecurity.None;
        }
    }

    // ---- Navigation -------------------------------------------------------------------------

    internal async void Navigate(OmniboxResult target)
    {
        try
        {
            Draft = null;
            if (InternalPages.IsInternal(target.Url))
            {
                var page = InternalPages.Normalize(target.Url);
                if (_view is not null) _window.OpenInternal(page);
                else ShowInternal(page);
                return;
            }

            _httpFallback = target.HttpFallback;
            Url = target.Url;
            if (IsInternalTitle(Title)) Title = target.Url;
            IsLoading = true;
            Notice = null;
            _window.OnTabChanged(this);
            if (!await StartViewAsync()) return;
            _window.ShowContent(this);
            _window.OnViewReady(this);
            try { Core!.Navigate(target.Url); }
            catch (ArgumentException)
            {
                // Not an address the engine accepts, so treat it as a search.
                Core!.Navigate(Omnibox.SearchUrl(target.Url, App.Current.Settings.SearchTemplate));
            }
        }
        catch (Exception e) when (IsEngineFailure(e)) { OnEngineFailure(e); }
    }

    private void ShowInternal(string page)
    {
        Url = page;
        Title = InternalPages.TitleOf(page);
        Icon = null;
        Page = null;
        _window.ShowContent(this);
        _window.OnTabChanged(this);
    }

    private static bool IsInternalTitle(string title) => title == InternalPages.TitleOf(InternalPages.NewTab);

    internal void GoBack() { if (CanGoBack) _view!.GoBack(); }
    internal void GoForward() { if (CanGoForward) _view!.GoForward(); }

    internal async void Reload(bool ignoreCache = false)
    {
        Notice = null;
        if (Core is null)
        {
            if (!IsInternal) Navigate(new OmniboxResult(Url, false));
            return;
        }
        try
        {
            if (ignoreCache) await Core.CallDevToolsProtocolMethodAsync("Page.reload", "{\"ignoreCache\":true}");
            else Core.Reload();
        }
        catch (Exception e) when (IsEngineFailure(e)) { Discard(); Navigate(new OmniboxResult(Url, false)); }
    }

    internal void StopLoading()
    {
        Core?.Stop();
        IsLoading = false;
        _window.OnTabChanged(this);
    }

    internal void SetZoom(double factor)
    {
        if (_view is null) return;
        _view.ZoomFactor = Math.Clamp(Math.Round(factor, 2), 0.25, 5);
    }

    internal void ToggleMute()
    {
        if (Core is not null) Core.IsMuted = !Core.IsMuted;
    }

    // ---- The web view -----------------------------------------------------------------------

    /// <summary>Creates the web view if there is none. Returns false if that failed or the tab was closed.</summary>
    internal Task<bool> StartViewAsync() => _starting ??= CreateViewAsync();

    private async Task<bool> CreateViewAsync()
    {
        var view = new WebView2 { Visibility = Visibility.Hidden };
        try
        {
            var environment = await App.Current.Engine.GetAsync();
            if (_closed) return false;
            var options = environment.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = _window.IsPrivate;
            _view = view;
            _window.Host(view);
            await view.EnsureCoreWebView2Async(environment, options);
            if (_closed || _view != view) { _window.Unhost(view); view.Dispose(); return false; }
            Attach(view.CoreWebView2);
            await view.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(PageScript);
            _rest = TabRest.Awake;
            IsResting = false;
            return true;
        }
        catch (Exception e) when (IsEngineFailure(e))
        {
            _window.Unhost(view);
            view.Dispose();
            _view = null;
            _starting = null;
            OnEngineFailure(e);
            return false;
        }
    }

    private void Attach(CoreWebView2 core)
    {
        Engine.Configure(core.Profile);
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsSwipeNavigationEnabled = true;

        core.NavigationStarting += (_, _) =>
        {
            IsLoading = true;
            Notice = null;
            _window.OnTabChanged(this);
        };
        core.SourceChanged += (_, e) =>
        {
            Url = core.Source;
            if (!e.IsNewDocument) AddHistory(core.DocumentTitle);
            _window.OnTabChanged(this);
        };
        core.ContentLoading += (_, e) =>
        {
            _committed = true;
            _hasUnsavedInput = false;
            if (e.IsErrorPage) return;
            _httpFallback = null;
            Icon = App.Current.Favicons.Get(Url);
            AddHistory("");
        };
        core.NavigationCompleted += (_, e) => OnNavigationCompleted(core, e);
        core.HistoryChanged += (_, _) => _window.OnTabChanged(this);
        core.DocumentTitleChanged += (_, _) =>
        {
            Title = core.DocumentTitle.Length > 0 ? core.DocumentTitle : Omnibox.Display(Url);
            if (!_window.IsPrivate) App.Current.History.UpdateTitle(Url, core.DocumentTitle);
            _window.OnTabChanged(this);
        };
        core.FaviconChanged += (_, _) => LoadFavicon(core);
        core.IsDocumentPlayingAudioChanged += (_, _) => IsAudible = core.IsDocumentPlayingAudio;
        core.IsMutedChanged += (_, _) => IsMuted = core.IsMuted;
        core.ContainsFullScreenElementChanged += (_, _) => _window.OnPageFullScreen(this, core.ContainsFullScreenElement);
        core.NewWindowRequested += OnNewWindowRequested;
        core.WindowCloseRequested += (_, _) => Later(() => _window.CloseTab(this));
        core.DownloadStarting += OnDownloadStarting;
        core.NotificationReceived += OnNotificationReceived;
        core.PermissionRequested += OnPermissionRequested;
        core.ProcessFailed += OnProcessFailed;
        core.ContextMenuRequested += OnContextMenuRequested;
        core.WebMessageReceived += (_, e) =>
        {
            var message = e.WebMessageAsJson.Trim('"');
            if (message == "nexus:middle") _middleClick = DateTime.UtcNow;
            else if (message.StartsWith("nexus:key:", StringComparison.Ordinal) && message.Length == 11)
                Later(() => _window.OnPageShortcut(this, message[10]));
        };
        core.ServerCertificateErrorDetected += (_, e) => BadCertificates.Add(Omnibox.HostOf(e.RequestUri));
        _view!.ZoomFactorChanged += (_, _) => _window.OnTabChanged(this);
    }

    private void OnNavigationCompleted(CoreWebView2 core, CoreWebView2NavigationCompletedEventArgs e)
    {
        IsLoading = false;
        // The user typed "example.com", HTTPS was assumed, and the site has only HTTP.
        if (!e.IsSuccess && _httpFallback is { } fallback && e.WebErrorStatus is
                CoreWebView2WebErrorStatus.CannotConnect or CoreWebView2WebErrorStatus.ServerUnreachable or
                CoreWebView2WebErrorStatus.Timeout or CoreWebView2WebErrorStatus.ConnectionReset or
                CoreWebView2WebErrorStatus.ConnectionAborted)
        {
            _httpFallback = null;
            Later(() => { if (Core == core) core.Navigate(fallback); });
        }
        else if (e.IsSuccess && !_window.IsPrivate) App.Current.History.UpdateTitle(Url, core.DocumentTitle);
        _window.OnTabChanged(this);
    }

    private void AddHistory(string title)
    {
        if (!_window.IsPrivate) App.Current.History.Add(Url, title, DateTime.UtcNow);
    }

    private async void LoadFavicon(CoreWebView2 core)
    {
        try
        {
            if (core.FaviconUri.Length == 0) { Icon = null; return; }
            var url = Url;
            using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            if (url == Url) Icon = App.Current.Favicons.Store(url, copy.ToArray(), !_window.IsPrivate);
        }
        catch (Exception e) when (IsEngineFailure(e) || e is IOException) { }
    }

    private async void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        // Windows that open without a click are pop-ups.
        if (!e.IsUserInitiated)
        {
            var blocked = e.Uri;
            Notice = new TabNotice($"Спливаюче вікно заблоковано: {Omnibox.HostOf(blocked)}", "Відкрити",
                () => _window.OpenUrl(blocked, background: false, this));
            return;
        }

        var background = Keyboard.Modifiers == ModifierKeys.Control || DateTime.UtcNow - _middleClick < TimeSpan.FromSeconds(1.5);
        _middleClick = default;
        using var deferral = e.GetDeferral();
        try
        {
            // Handing over a real view keeps window.opener working, which sign-in pages depend on.
            var tab = _window.AddTab(e.Uri, background, this, loadedByOpener: true);
            if (await tab.StartViewAsync())
            {
                e.NewWindow = tab.Core;
                if (tab.IsSelected) _window.ShowContent(tab);
            }
        }
        catch (Exception error) when (IsEngineFailure(error)) { App.Log(error); }
    }

    private void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        if (!e.ContextMenuTarget.HasSelection || App.Current.Engine.Environment is not { } environment) return;
        var text = e.ContextMenuTarget.SelectionText.Trim();
        if (text.Length == 0) return;
        var shown = text.Length > 30 ? text[..30].ReplaceLineEndings(" ") + "…" : text.ReplaceLineEndings(" ");
        var item = environment.CreateContextMenuItem($"Шукати «{shown.Replace("&", "&&")}»", null, CoreWebView2ContextMenuItemKind.Command);
        item.CustomItemSelected += (_, _) =>
            Later(() => _window.OpenUrl(Omnibox.SearchUrl(text, App.Current.Settings.SearchTemplate), background: false, this));
        e.MenuItems.Insert(0, item);
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        e.Handled = true; // Shown in NEXUS's own list instead of the Edge bubble.
        if (!App.Current.Settings.AskWhereToSave)
        {
            Track(e);
            return;
        }

        var deferral = e.GetDeferral();
        Later(() =>
        {
            using (deferral)
            {
                var dialog = new SaveFileDialog
                {
                    FileName = Path.GetFileName(e.ResultFilePath),
                    InitialDirectory = Path.GetDirectoryName(e.ResultFilePath),
                    Filter = "Усі файли|*.*",
                };
                if (dialog.ShowDialog(_window) == true)
                {
                    e.ResultFilePath = dialog.FileName;
                    Track(e);
                }
                else e.Cancel = true;
            }
        });
    }

    private void Track(CoreWebView2DownloadStartingEventArgs e)
    {
        var item = App.Current.Downloads.Add(e.DownloadOperation, e.ResultFilePath, _window.IsPrivate);
        _downloads++;
        item.Finished += () =>
        {
            _downloads--;
            if (_closed && _downloads == 0) Later(DisposeView);
        };
        IsLoading = false;
        _window.OnDownloadStarted();
        // A tab that was opened only to start this download has nothing to show.
        if (!_committed && Opener is not null) Later(() => _window.CloseTab(this));
    }

    /// <summary>The engine asks about the camera, location and so on itself, but silently refuses notifications.</summary>
    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        if (e.PermissionKind != CoreWebView2PermissionKind.Notifications) return;
        var deferral = e.GetDeferral();
        void Answer(CoreWebView2PermissionState state) => TryEngine(() =>
        {
            e.State = state;
            e.SavesInProfile = state != CoreWebView2PermissionState.Default;
            deferral.Complete();
        });
        var site = Omnibox.HostOf(e.Uri);
        Later(() =>
        {
            if (_closed) { Answer(CoreWebView2PermissionState.Default); return; }
            Notice = new TabNotice($"{site} хоче надсилати вам сповіщення.",
                "Дозволити", () => Answer(CoreWebView2PermissionState.Allow),
                "Заборонити", () => Answer(CoreWebView2PermissionState.Deny),
                Dismissed: () => Answer(CoreWebView2PermissionState.Default));
        });
    }

    private void OnNotificationReceived(object? sender, CoreWebView2NotificationReceivedEventArgs e)
    {
        var notification = e.Notification;
        e.Handled = Toasts.Show(notification.Title, notification.Body, Omnibox.HostOf(e.SenderOrigin),
            _window.IsPrivate ? null : App.Current.Favicons.FileOf(e.SenderOrigin),
            clicked: () =>
            {
                if (_closed) return;
                _window.Select(this);
                _window.BringToFront();
                TryEngine(notification.ReportClicked);
            },
            closed: () => TryEngine(notification.ReportClosed));
        if (e.Handled) TryEngine(notification.ReportShown);
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        switch (e.ProcessFailedKind)
        {
            case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                Later(() =>
                {
                    App.Current.Engine.Reset();
                    Discard();
                    if (IsSelected) Notice = new TabNotice("Рушій сторінок несподівано завершив роботу.", "Відновити", () => Reload());
                });
                break;
            case CoreWebView2ProcessFailedKind.RenderProcessExited:
                IsLoading = false;
                Notice = new TabNotice("Сторінка несподівано завершила роботу.", "Перезавантажити", () => Reload());
                break;
            case CoreWebView2ProcessFailedKind.RenderProcessUnresponsive:
                Notice = new TabNotice("Сторінка не відповідає.", "Перезавантажити", () => Reload());
                break;
            // The engine restarts its GPU and utility processes by itself.
        }
    }

    // ---- Visibility and sleep ---------------------------------------------------------------

    /// <summary>Shows or hides the web view; a hidden one stops rendering.</summary>
    internal void SetShown(bool shown)
    {
        if (shown != _isShown) LastShown = DateTime.UtcNow;
        _isShown = shown;
        if (_view is null) return;
        if (shown && _rest != TabRest.Awake) Wake();
        _view.Visibility = shown ? Visibility.Visible : Visibility.Hidden;
    }

    private void Wake()
    {
        TryEngine(() =>
        {
            if (Core is { } core)
            {
                if (core.IsSuspended) core.Resume();
                core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            }
        });
        _rest = TabRest.Awake;
        IsResting = false;
    }

    /// <summary>Called every so often for tabs that are not on screen.</summary>
    internal async Task RestAsync(MemorySaver mode, uint memoryLoad)
    {
        if (_isShown || Core is not { } core || _starting is not { IsCompletedSuccessfully: true }) return;
        var busy = IsLoading || _downloads > 0 || _hasUnsavedInput || core.IsDocumentPlayingAudio;
        var target = SleepPolicy.Decide(mode, new TabActivity(DateTime.UtcNow - LastShown, busy, IsPinned, memoryLoad));
        if (target <= _rest) return;
        try
        {
            if (target == TabRest.LowMemory) core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            if (target >= TabRest.Suspended && !core.IsSuspended)
            {
                // Asked before suspending, because a suspended page cannot answer.
                _hasUnsavedInput = await core.ExecuteScriptAsync(UnsavedInputScript) == "true";
                if (_hasUnsavedInput || _isShown || Core != core) return;
                await core.TrySuspendAsync();
                if (_isShown) { Wake(); return; }
            }
            if (target == TabRest.Discarded) Discard();
            else
            {
                _rest = target;
                IsResting = core.IsSuspended;
            }
        }
        catch (Exception e) when (IsEngineFailure(e)) { }
    }

    /// <summary>Unloads the page and keeps only its address; selecting the tab loads it again.</summary>
    internal void Discard()
    {
        if (_view is null) return;
        DisposeView();
        IsLoading = false;
        IsAudible = false;
        IsResting = true;
        _window.OnTabChanged(this);
    }

    internal void MarkUnloaded() => IsResting = true;

    internal void Close()
    {
        _closed = true;
        Notice = null;
        // A running download belongs to the view, so the hidden view lives until it ends.
        if (_downloads > 0) SetShown(false);
        else DisposeView();
    }

    private void DisposeView()
    {
        if (_view is not { } view) return;
        _view = null;
        _starting = null;
        _window.Unhost(view);
        view.Dispose();
    }

    // ---- Engine errors ----------------------------------------------------------------------

    private void OnEngineFailure(Exception e)
    {
        App.Log(e);
        IsLoading = false;
        if (_closed) return;
        var installer = Path.Combine(AppContext.BaseDirectory, "MicrosoftEdgeWebview2Setup.exe");
        Notice = e is WebView2RuntimeNotFoundException && File.Exists(installer)
            ? new TabNotice("Немає компонента Microsoft Edge WebView2, без якого сторінки не відкриваються.", "Встановити",
                () => System.Diagnostics.Process.Start(installer, "/install"))
            : new TabNotice("Не вдалося запустити рушій сторінок.", "Спробувати ще раз", () => Navigate(new OmniboxResult(Url, false)));
        _window.OnTabChanged(this);
    }

    private static bool IsEngineFailure(Exception e) =>
        e is COMException or InvalidOperationException or WebView2RuntimeNotFoundException or UnauthorizedAccessException or ArgumentException;

    private static void TryEngine(Action action)
    {
        try { action(); }
        catch (Exception e) when (IsEngineFailure(e)) { }
    }

    /// <summary>Runs after the engine's event handler returns; closing a view inside one would deadlock.</summary>
    private void Later(Action action) => _window.Dispatcher.BeginInvoke(action);
}
