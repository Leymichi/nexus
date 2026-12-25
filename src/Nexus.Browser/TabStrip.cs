using System.Windows;
using System.Windows.Controls;
using Nexus.Browser.Browsing;

namespace Nexus.Browser;

/// <summary>Lays tabs out in one row and shrinks them evenly so that all of them stay reachable.</summary>
public sealed class TabStripPanel : Panel
{
    private const double MaxTab = 220, PinnedTab = 44;

    private static bool IsPinned(UIElement child) => (child as FrameworkElement)?.DataContext is BrowserTab { IsPinned: true };

    private double TabWidth(double available)
    {
        var pinned = InternalChildren.Cast<UIElement>().Count(IsPinned);
        var rest = InternalChildren.Count - pinned;
        return rest == 0 ? 0 : Math.Clamp((available - pinned * PinnedTab) / rest, 0, MaxTab);
    }

    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsInfinity(available.Width) ? MaxTab : TabWidth(available.Width);
        var total = 0.0;
        var height = 0.0;
        foreach (UIElement child in InternalChildren)
        {
            var w = IsPinned(child) ? PinnedTab : width;
            child.Measure(new Size(w, available.Height));
            total += w;
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(Math.Min(total, available.Width), height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var width = TabWidth(final.Width);
        var x = 0.0;
        foreach (UIElement child in InternalChildren)
        {
            var w = IsPinned(child) ? PinnedTab : width;
            child.Arrange(new Rect(x, 0, w, final.Height));
            x += w;
        }
        return final;
    }
}

/// <summary>The tab list followed directly by the "new tab" button, with the rest left free for dragging the window.</summary>
public sealed class TabBarPanel : Panel
{
    protected override Size MeasureOverride(Size available)
    {
        var (list, button) = (InternalChildren[0], InternalChildren[1]);
        button.Measure(available);
        list.Measure(new Size(Math.Max(0, available.Width - button.DesiredSize.Width), available.Height));
        return new Size(list.DesiredSize.Width + button.DesiredSize.Width, Math.Max(list.DesiredSize.Height, button.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (list, button) = (InternalChildren[0], InternalChildren[1]);
        list.Arrange(new Rect(0, 0, list.DesiredSize.Width, final.Height));
        button.Arrange(new Rect(list.DesiredSize.Width, 0, button.DesiredSize.Width, final.Height));
        return final;
    }
}
