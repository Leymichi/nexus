using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;
using Nexus.Browser.Browsing;
using Nexus.Browser.Platform;

namespace Nexus.Browser;

/// <summary>Window frame, full screen, theme, tab dragging and keyboard shortcuts.</summary>
public partial class MainWindow
{
    private IntPtr _handle;
    private bool _fullScreen, _pageFullScreen;
    private WindowState _stateBeforeFullScreen;
    private WindowChrome? _chrome;
    private DispatcherTimer? _hintTimer;

    private void InitializeChrome()
    {
        _chrome = new WindowChrome
        {
            CaptionHeight = 40,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0, 1, 0, 0),
            CornerRadius = default,
            UseAeroCaptionButtons = false,
            // The standard side borders stay outside the page, so the window can be resized
            // from its edges even though the web view fills it completely.
            NonClientFrameEdges = NonClientFrameEdges.Left | NonClientFrameEdges.Right | NonClientFrameEdges.Bottom,
        };
        WindowChrome.SetWindowChrome(this, _chrome);
        RestorePlacement();
        Theme.Changed += OnThemeChanged;
        if (IsPrivate) Resources.MergedDictionaries.Add(Theme.Load(true));
        StateChanged += (_, _) => OnStateChanged();
        Deactivated += (_, _) => Suggestions.IsOpen = false;
        LocationChanged += (_, _) => CloseOverlays();
        DragOver += (_, e) => { e.Effects = DroppedLink(e.Data) is null ? DragDropEffects.None : DragDropEffects.Link; e.Handled = true; };
        Drop += (_, e) => { if (DroppedLink(e.Data) is { } link) OpenTyped(link); };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_handle)!.AddHook(WindowProcedure);
        OnThemeChanged();
        OnStateChanged();
    }

    private static string? DroppedLink(IDataObject data) =>
        data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files ? new Uri(files[0]).AbsoluteUri
        : data.GetData(DataFormats.UnicodeText) as string;

    private void OnThemeChanged()
    {
        if (_handle != IntPtr.Zero) Native.SetDarkFrame(_handle, IsPrivate || Theme.IsDark);
    }

    internal void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Native.SetForegroundWindow(_handle);
    }

    // ---- Placement --------------------------------------------------------------------------

    private void RestorePlacement()
    {
        if (App.Current.Settings.Window is not { Width: > 0, Height: > 0 } saved)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            return;
        }
        var offset = App.Current.BrowserWindows.Count(w => w != this) * 28;
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        Width = Math.Min(saved.Width, screen.Width);
        Height = Math.Min(saved.Height, screen.Height);
        // The monitor it was on may be gone; the title bar must stay within reach.
        var titleBar = new Rect(saved.Left + offset + 60, saved.Top + offset, Math.Max(1, Width - 120), 40);
        if (screen.Contains(titleBar))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            (Left, Top) = (saved.Left + offset, saved.Top + offset);
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (saved.Maximized) WindowState = WindowState.Maximized;
    }

    private void SavePlacement()
    {
        if (_fullScreen) LeaveFullScreen();
        var bounds = RestoreBounds;
        if (bounds.IsEmpty) return;
        App.Current.Settings.Window = new WindowPlacement
        {
            Left = bounds.Left, Top = bounds.Top, Width = bounds.Width, Height = bounds.Height,
            Maximized = WindowState == WindowState.Maximized,
        };
        App.Current.SaveSettings();
    }

    private void OnStateChanged()
    {
        var maximized = WindowState == WindowState.Maximized;
        Root.Margin = new Thickness(0, maximized && !_fullScreen ? Native.MaximizedOverhang(_handle) : 0, 0, 0);
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        // A minimized window has nothing to draw.
        _selected?.SetShown(WindowState != WindowState.Minimized);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        OnStateChanged();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeClick(object sender, RoutedEventArgs e) => ToggleMaximized();
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
    private void ToggleMaximized() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>Tells Windows 11 where the maximize button is, which makes Snap Layouts appear over it.</summary>
    private IntPtr WindowProcedure(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message)
        {
            case Native.WM_NCHITTEST when !_fullScreen && IsOverMaximize(lParam):
                handled = true;
                MaximizeButton.Tag = "Hover";
                return Native.HTMAXBUTTON;
            case Native.WM_NCHITTEST or Native.WM_NCMOUSELEAVE:
                MaximizeButton.Tag = null;
                break;
            case Native.WM_NCLBUTTONDOWN when wParam == Native.HTMAXBUTTON:
                handled = true;
                break;
            case Native.WM_NCLBUTTONUP when wParam == Native.HTMAXBUTTON:
                handled = true;
                MaximizeButton.Tag = null;
                ToggleMaximized();
                break;
        }
        return IntPtr.Zero;
    }

    private bool IsOverMaximize(IntPtr position)
    {
        if (!MaximizeButton.IsVisible || PresentationSource.FromVisual(MaximizeButton) is null) return false;
        var packed = position.ToInt64();
        var point = MaximizeButton.PointFromScreen(new Point((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF)));
        return new Rect(MaximizeButton.RenderSize).Contains(point);
    }

    // ---- Full screen ------------------------------------------------------------------------

    internal void ToggleFullScreen()
    {
        if (_fullScreen) LeaveFullScreen();
        else EnterFullScreen("Щоб вийти з повноекранного режиму, натисніть F11");
    }

    internal void OnPageFullScreen(BrowserTab tab, bool enter)
    {
        if (tab != _selected) return;
        if (enter && !_fullScreen)
        {
            _pageFullScreen = true;
            EnterFullScreen("Щоб вийти з повноекранного режиму, натисніть Esc");
        }
        else if (!enter && _pageFullScreen) LeaveFullScreen();
    }

    private void EnterFullScreen(string hint)
    {
        CloseOverlays();
        _stateBeforeFullScreen = WindowState;
        _fullScreen = true;
        TitleBar.Visibility = Toolbar.Visibility = BookmarksBar.Visibility = Visibility.Collapsed;
        ContentFrame.BorderThickness = default;
        // Windows covers the taskbar only if the window is maximized after it has lost its frame.
        if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
        WindowChrome.SetWindowChrome(this, null);
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Maximized;
        OnStateChanged();
        FocusPage();

        FullScreenHintText.Text = hint;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_fullScreen) return;
            FullScreenHint.HorizontalOffset = Math.Max(0, (ContentFrame.ActualWidth - 460) / 2);
            FullScreenHint.IsOpen = true;
            _hintTimer?.Stop();
            _hintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _hintTimer.Tick += (_, _) => { _hintTimer.Stop(); FullScreenHint.IsOpen = false; };
            _hintTimer.Start();
        }, DispatcherPriority.Loaded);
    }

    private void LeaveFullScreen()
    {
        if (!_fullScreen) return;
        var pageAsked = _pageFullScreen;
        _fullScreen = _pageFullScreen = false;
        FullScreenHint.IsOpen = false;
        WindowState = WindowState.Normal;
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.CanResize;
        WindowChrome.SetWindowChrome(this, _chrome);
        WindowState = _stateBeforeFullScreen;
        TitleBar.Visibility = Toolbar.Visibility = Visibility.Visible;
        ContentFrame.BorderThickness = new Thickness(0, 1, 0, 0);
        RebuildBookmarksBar();
        OnStateChanged();
        if (pageAsked && _selected?.Core is { ContainsFullScreenElement: true } core)
            _ = core.ExecuteScriptAsync("document.exitFullscreen()");
    }

    // ---- Dragging and clicking tabs ---------------------------------------------------------

    private BrowserTab? _dragged;
    private double _dragStart;
    private bool _dragging;

    private static BrowserTab? TabAt(object source)
    {
        for (var element = source as DependencyObject; element is Visual; element = VisualTreeHelper.GetParent(element))
        {
            if (element is Button) return null;
            if (element is ListBoxItem { DataContext: BrowserTab tab }) return tab;
        }
        return null;
    }

    private void InitializeTabDragging()
    {
        TabList.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (TabAt(e.OriginalSource) is not { } tab) return;
            // Handled here because a list box would select every tab the mouse is dragged over.
            e.Handled = true;
            Select(tab);
            _dragged = tab;
            _dragStart = e.GetPosition(TabList).X;
            _dragging = false;
            TabList.CaptureMouse();
        };
        TabList.PreviewMouseMove += (_, e) =>
        {
            if (_dragged is null) return;
            var x = e.GetPosition(TabList).X;
            _dragging |= Math.Abs(x - _dragStart) > 8;
            if (_dragging) DragTo(x);
        };
        TabList.PreviewMouseLeftButtonUp += (_, _) => TabList.ReleaseMouseCapture();
        TabList.LostMouseCapture += (_, _) => _dragged = null;
        TabList.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || TabAt(e.OriginalSource) is not { } tab) return;
            e.Handled = true;
            CloseTab(tab);
        };
        TabList.PreviewMouseRightButtonDown += (_, e) => e.Handled = true;
        TabList.PreviewMouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (TabAt(e.OriginalSource) is { } tab) ShowTabMenu(tab);
        };
        TabList.SelectionChanged += (_, _) =>
        {
            // Arrow keys and screen readers select through the list itself.
            if (TabList.SelectedItem is BrowserTab tab) Select(tab);
        };
    }

    private void DragTo(double x)
    {
        var from = Tabs.IndexOf(_dragged!);
        var pinned = Tabs.Count(t => t.IsPinned);
        var (first, last) = _dragged!.IsPinned ? (0, pinned - 1) : (pinned, Tabs.Count - 1);
        for (var i = first; i <= last; i++)
        {
            if (i == from || TabList.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem item) continue;
            var left = item.TranslatePoint(default, TabList).X;
            var middle = left + item.ActualWidth / 2;
            if (x < left || x > left + item.ActualWidth || (i < from ? x > middle : x < middle)) continue;
            Tabs.Move(from, i);
            TabList.SelectedItem = _selected;
            return;
        }
    }

    private void OnTabCloseClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is BrowserTab tab) CloseTab(tab);
    }

    private void OnTabMuteClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is BrowserTab tab) tab.ToggleMute();
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (e.ChangedButton == MouseButton.XButton1) _selected?.GoBack();
        else if (e.ChangedButton == MouseButton.XButton2) _selected?.GoForward();
    }

    // ---- Keyboard ---------------------------------------------------------------------------

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // Keys pressed inside a page arrive here too: WebView2 forwards them before acting on them.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var pageFirst = e.OriginalSource is WebView2 && IsSharedWithPages(key) && Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (!pageFirst && FindShortcut(key, Keyboard.Modifiers) is { } action)
        {
            e.Handled = true;
            // The page's process waits for this handler, so the work itself is done after it returns.
            Dispatcher.BeginInvoke(action);
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    /// <summary>Letters that web apps commonly use with Ctrl; the page decides first and reports back if it did not.</summary>
    private static bool IsSharedWithPages(Key key) =>
        key is Key.D or Key.F or Key.G or Key.H or Key.J or Key.O or Key.P or Key.S;

    internal void OnPageShortcut(BrowserTab tab, char letter)
    {
        // A page can send this message by itself, so the key must really be held down.
        if (tab != _selected || !IsActive || !Enum.TryParse<Key>(letter.ToString(), out var key) || !IsSharedWithPages(key)) return;
        if (Native.IsKeyDown(KeyInterop.VirtualKeyFromKey(key)) && Native.IsKeyDown(0x11 /* VK_CONTROL */))
            FindShortcut(key, ModifierKeys.Control | (Native.IsKeyDown(0x10 /* VK_SHIFT */) ? ModifierKeys.Shift : 0))?.Invoke();
    }

    private Action? FindShortcut(Key key, ModifierKeys modifiers)
    {
        const ModifierKeys none = ModifierKeys.None, ctrl = ModifierKeys.Control, shift = ModifierKeys.Shift, alt = ModifierKeys.Alt;
        const ModifierKeys ctrlShift = ctrl | shift;
        var tab = _selected;
        if (tab is null) return null;

        if (modifiers == ctrl && key is >= Key.D1 and <= Key.D8 && key - Key.D1 < Tabs.Count) return () => Select(Tabs[key - Key.D1]);
        return (modifiers, key) switch
        {
            (ctrl, Key.D9) => () => Select(Tabs[^1]),
            (ctrl, Key.T) => NewTab,
            (ctrl, Key.N) => () => App.Current.NewWindow(false),
            (ctrlShift, Key.N) => () => App.Current.NewWindow(true),
            (ctrl, Key.W or Key.F4) => () => CloseTab(tab),
            (ctrlShift, Key.W) => Close,
            (ctrlShift, Key.T) => ReopenClosedTab,
            (ctrl, Key.Tab or Key.PageDown) => () => SelectNext(1),
            (ctrlShift, Key.Tab) or (ctrl, Key.PageUp) => () => SelectNext(-1),
            (ctrl, Key.L) or (alt, Key.D) or (none, Key.F6) => FocusAddress,
            (alt, Key.Left) or (none, Key.BrowserBack) => tab.GoBack,
            (alt, Key.Right) or (none, Key.BrowserForward) => tab.GoForward,
            (alt, Key.Home) or (none, Key.BrowserHome) => GoHome,
            (ctrl, Key.R) or (none, Key.F5 or Key.BrowserRefresh) => () => tab.Reload(),
            (ctrlShift, Key.R) or (ctrl or shift, Key.F5) => () => tab.Reload(ignoreCache: true),
            (ctrl, Key.F) => ShowFind,
            (ctrl, Key.G) or (none, Key.F3) => () => FindNext(false),
            (ctrlShift, Key.G) or (shift, Key.F3) => () => FindNext(true),
            (ctrl, Key.D) => BookmarkCurrent,
            (ctrl, Key.H) => () => OpenInternal(InternalPages.History),
            (ctrl, Key.J) => () => OpenInternal(InternalPages.Downloads),
            (ctrlShift, Key.O) => () => OpenInternal(InternalPages.Bookmarks),
            (ctrlShift, Key.B) => ToggleBookmarksBar,
            (ctrlShift, Key.Delete) => () => OpenInternal(InternalPages.Settings),
            (ctrl, Key.P) when tab.Core is not null => Print,
            (ctrl, Key.S) when tab.Core is not null => SavePage,
            (ctrl or ctrlShift, Key.OemPlus or Key.Add) => () => tab.SetZoom(tab.Zoom + 0.1),
            (ctrl, Key.OemMinus or Key.Subtract) => () => tab.SetZoom(tab.Zoom - 0.1),
            (ctrl, Key.D0 or Key.NumPad0) => () => tab.SetZoom(1),
            (none, Key.F11) => ToggleFullScreen,
            (none, Key.F12) or (ctrlShift, Key.I) when tab.Core is not null => () => tab.Core?.OpenDevToolsWindow(),
            (none, Key.Escape) when tab.IsLoading && !Address.IsKeyboardFocused && !FindText.IsKeyboardFocused => tab.StopLoading,
            _ => null,
        };
    }
}
