using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Nexus.Browser.Pages;

/// <summary>Drawn by WPF, not by the web engine, so a new tab opens at once and costs almost no memory.</summary>
public partial class NewTabPage : UserControl
{
    private readonly MainWindow _window;

    public NewTabPage(MainWindow window)
    {
        _window = window;
        InitializeComponent();
        if (window.IsPrivate) PrivateNote.Visibility = Visibility.Visible;
        else Loaded += async (_, _) =>
        {
            var history = App.Current.History;
            var sites = await Task.Run(() => history.TopSites(8, DateTime.UtcNow.AddDays(-60)));
            Sites.Children.Clear();
            foreach (var site in sites) Sites.Children.Add(Tile(site));
        };
    }

    private Button Tile(TopSite site)
    {
        var host = HistoryStore.TrimWww(Omnibox.HostOf(site.Url));
        UIElement picture = App.Current.Favicons.Get(site.Url) is { } icon
            ? new Image { Source = icon, Width = 28, Height = 28 }
            : new TextBlock { Text = host[..1].ToUpperInvariant(), FontSize = 22, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center };
        var badge = new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(12), Child = picture };
        badge.SetResourceReference(Border.BackgroundProperty, "Surface");
        ((FrameworkElement)picture).HorizontalAlignment = HorizontalAlignment.Center;
        ((FrameworkElement)picture).VerticalAlignment = VerticalAlignment.Center;
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);

        var label = new TextBlock { Text = host, Margin = new Thickness(0, 9, 0, 0), TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var tile = new Button
        {
            Style = (Style)FindResource("BaseButton"), Width = 124, Height = 106, Margin = new Thickness(4), Padding = new Thickness(6),
            Content = new StackPanel { Children = { badge, label } }, ToolTip = site.Title,
        };
        System.Windows.Automation.AutomationProperties.SetName(tile, site.Title);
        tile.Click += (_, _) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control) _window.OpenUrl(site.Url, background: true);
            else _window.Selected?.Navigate(new OmniboxResult(site.Url, false));
        };
        return tile;
    }

    private void OnQueryKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Query.Text.Trim().Length == 0) return;
        e.Handled = true;
        _window.Selected?.Navigate(MainWindow.Resolve(Query.Text));
    }
}
