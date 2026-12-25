using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Nexus.Browser.Browsing;

namespace Nexus.Browser;

public sealed record Suggestion(string Glyph, string Text, string Detail, OmniboxResult Target);

/// <summary>The address bar with its suggestions, and finding text in the page.</summary>
public partial class MainWindow
{
    private bool _settingAddress;
    private string _typed = "";
    private CoreWebView2Find? _find;

    private void InitializeAddressBar()
    {
        Address.TextChanged += OnAddressTextChanged;
        Address.PreviewKeyDown += OnAddressKeyDown;
        Address.GotKeyboardFocus += (_, _) =>
        {
            AddressBox.SetResourceReference(Border.BorderBrushProperty, "Accent");
            // The full address, so that copying it gives a working link.
            if (_selected is { Draft: null } tab) SetAddress(tab.Url == InternalPages.NewTab ? "" : tab.Url);
            Address.SelectAll();
        };
        Address.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (Address.IsKeyboardFocused) return;
            Address.Focus();
            e.Handled = true;
        };
        Address.LostKeyboardFocus += (_, _) =>
        {
            AddressBox.BorderBrush = System.Windows.Media.Brushes.Transparent;
            Suggestions.IsOpen = false;
            ShowAddress();
        };
    }

    private void SetAddress(string text)
    {
        _settingAddress = true;
        Address.Text = text;
        _settingAddress = false;
    }

    private void ShowAddress()
    {
        if (_selected is not { } tab) return;
        var text = tab.Draft ?? Omnibox.Display(tab.Url);
        if (Address.Text != text) SetAddress(text);
    }

    internal void FocusAddress() => FocusAddress(onlyIfBlank: false);

    /// <param name="onlyIfBlank">Skips it if the tab has started opening a page in the meantime.</param>
    private void FocusAddress(bool onlyIfBlank)
    {
        if (_fullScreen) return;
        // Deferred so that a tab being opened does not take the focus back.
        Dispatcher.BeginInvoke(() =>
        {
            if (onlyIfBlank && _selected?.Url != InternalPages.NewTab) return;
            Address.Focus();
            Address.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void OnAddressTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_settingAddress || _selected is not { } tab) return;
        _typed = Address.Text;
        tab.Draft = _typed.Length > 0 ? _typed : null;
        if (_typed.Trim().Length == 0) { Suggestions.IsOpen = false; return; }
        // The engine starts while the user is still typing, so the first page opens without a wait.
        if (_typed.Length == 1) _ = App.Current.Engine.GetAsync();
        SuggestionList.ItemsSource = Suggest(_typed);
        SuggestionList.SelectedIndex = -1;
        Suggestions.IsOpen = true;
    }

    private static List<Suggestion> Suggest(string text)
    {
        var target = Resolve(text);
        var list = new List<Suggestion>
        {
            target.IsSearch ? new("\uE721", text.Trim(), "Пошук", target) : new("\uE774", target.Url, "Перейти", target),
        };
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var b in App.Current.Bookmarks.Items.Where(b => words.All(w =>
                     b.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase) || b.Url.Contains(w, StringComparison.OrdinalIgnoreCase))).Take(3))
            list.Add(new("\uE734", b.Title, Omnibox.Display(b.Url), new(b.Url, false)));
        foreach (var site in App.Current.History.Suggest(text, 6))
        {
            if (list.Any(s => s.Target.Url.TrimEnd('/') == site.Url.TrimEnd('/'))) continue;
            list.Add(new("\uE81C", site.Title.Length > 0 ? site.Title : Omnibox.Display(site.Url), Omnibox.Display(site.Url), new(site.Url, false)));
        }
        if (!target.IsSearch)
            list.Add(new("\uE721", text.Trim(), "Пошук", new(Omnibox.SearchUrl(text.Trim(), App.Current.Settings.SearchTemplate), true)));
        return list.Take(8).ToList();
    }

    private void OnAddressKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down or Key.Up when Suggestions.IsOpen:
                var count = SuggestionList.Items.Count + 1; // One extra position returns to the typed text.
                var position = (SuggestionList.SelectedIndex + 1 + (e.Key == Key.Down ? 1 : -1) + count) % count;
                SuggestionList.SelectedIndex = position - 1;
                SetAddress(SuggestionList.SelectedItem is Suggestion s ? s.Target.IsSearch ? s.Text : s.Target.Url : _typed);
                Address.CaretIndex = Address.Text.Length;
                e.Handled = true;
                break;
            case Key.Enter or Key.Return:
                e.Handled = true;
                var target = Suggestions.IsOpen && SuggestionList.SelectedItem is Suggestion chosen ? chosen.Target : Resolve(Address.Text);
                if (Address.Text.Trim().Length > 0) Go(target, inNewTab: Keyboard.Modifiers == ModifierKeys.Alt);
                break;
            case Key.System when e.SystemKey == Key.Enter && Address.Text.Trim().Length > 0:
                e.Handled = true;
                Go(Resolve(Address.Text), inNewTab: true);
                break;
            case Key.Escape:
                e.Handled = true;
                if (_selected is null) break;
                if (Suggestions.IsOpen) { Suggestions.IsOpen = false; break; }
                _selected.Draft = null;
                if (_selected.Url == InternalPages.NewTab) SetAddress("");
                else FocusPage();
                break;
        }
    }

    private void OnSuggestionClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is Suggestion chosen) Go(chosen.Target, inNewTab: false);
    }

    private void Go(OmniboxResult target, bool inNewTab)
    {
        Suggestions.IsOpen = false;
        if (_selected is not { } tab) return;
        tab.Draft = null;
        if (inNewTab) AddTab(target.Url);
        else tab.Navigate(target);
        // Leaves the address bar at once; the page takes the focus as soon as it exists.
        if (_selected?.View is not null) FocusPage();
        else Keyboard.Focus(PageHost);
        ShowAddress();
    }

    // ---- Find in page -----------------------------------------------------------------------

    private void InitializeFind()
    {
        FindText.TextChanged += (_, _) => StartFind();
        FindText.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) FindNext(Keyboard.Modifiers == ModifierKeys.Shift);
            else if (e.Key == Key.Escape) { HideFind(); FocusPage(); }
            else return;
            e.Handled = true;
        };
    }

    private void ShowFind()
    {
        if (_selected?.Core is null) return;
        FindBar.Visibility = Visibility.Visible;
        FindText.Focus();
        FindText.SelectAll();
        if (FindText.Text.Length > 0) StartFind();
    }

    private void HideFind()
    {
        if (FindBar.Visibility != Visibility.Visible) return;
        FindBar.Visibility = Visibility.Collapsed;
        StopFind();
    }

    private void StopFind()
    {
        if (_find is null) return;
        _find.MatchCountChanged -= OnFindChanged;
        _find.ActiveMatchIndexChanged -= OnFindChanged;
        try { _find.Stop(); }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
        _find = null;
        FindCount.Text = "";
    }

    private async void StartFind()
    {
        StopFind();
        if (FindText.Text.Length == 0 || _selected?.Core is not { } core || App.Current.Engine.Environment is not { } environment) return;
        try
        {
            var options = environment.CreateFindOptions();
            options.FindTerm = FindText.Text;
            options.SuppressDefaultFindDialog = true;
            options.ShouldHighlightAllMatches = true;
            _find = core.Find;
            _find.MatchCountChanged += OnFindChanged;
            _find.ActiveMatchIndexChanged += OnFindChanged;
            await _find.StartAsync(options);
            OnFindChanged(null, EventArgs.Empty);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or NotImplementedException) { App.Log(e); }
    }

    private void OnFindChanged(object? sender, object e)
    {
        if (_find is null) return;
        FindCount.Text = _find.MatchCount > 0 ? $"{Math.Max(1, _find.ActiveMatchIndex)} з {_find.MatchCount}" : "Немає збігів";
    }

    private void FindNext(bool backwards)
    {
        if (FindBar.Visibility != Visibility.Visible) { ShowFind(); return; }
        if (_find is null) StartFind();
        else if (backwards) _find.FindPrevious();
        else _find.FindNext();
    }

    private void OnFindPreviousClick(object sender, RoutedEventArgs e) => FindNext(true);
    private void OnFindNextClick(object sender, RoutedEventArgs e) => FindNext(false);
    private void OnFindCloseClick(object sender, RoutedEventArgs e) { HideFind(); FocusPage(); }
}
