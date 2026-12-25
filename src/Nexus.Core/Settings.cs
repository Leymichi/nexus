namespace Nexus.Core;

public enum AppTheme { System, Light, Dark }
public enum StartupMode { NewTab, RestoreSession, HomePage }
public enum MemorySaver { Off, Balanced, Maximum }
public enum TrackingLevel { Off, Basic, Balanced, Strict }

public sealed record SearchEngine(string Id, string Name, string Template)
{
    public const string CustomId = "custom";

    public static readonly IReadOnlyList<SearchEngine> BuiltIn =
    [
        new("google", "Google", "https://www.google.com/search?q=%s"),
        new("duckduckgo", "DuckDuckGo", "https://duckduckgo.com/?q=%s"),
        new("bing", "Bing", "https://www.bing.com/search?q=%s"),
        new("brave", "Brave Search", "https://search.brave.com/search?q=%s"),
        new("ecosia", "Ecosia", "https://www.ecosia.org/search?q=%s"),
    ];
}

public sealed class WindowPlacement
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }
}

public sealed class BrowserSettings
{
    public AppTheme Theme { get; set; } = AppTheme.System;
    public StartupMode Startup { get; set; } = StartupMode.NewTab;
    public string HomePage { get; set; } = "";
    public string SearchEngineId { get; set; } = "google";
    public string CustomSearchTemplate { get; set; } = "";
    public bool ShowBookmarksBar { get; set; } = true;
    public bool AskWhereToSave { get; set; }
    public string DownloadFolder { get; set; } = "";
    public MemorySaver MemorySaver { get; set; } = MemorySaver.Balanced;
    public TrackingLevel Tracking { get; set; } = TrackingLevel.Balanced;
    public bool SavePasswords { get; set; } = true;
    public bool Autofill { get; set; } = true;
    public bool DownloadNotifications { get; set; } = true;
    public WindowPlacement? Window { get; set; }

    public string SearchTemplate
    {
        get
        {
            if (SearchEngineId == SearchEngine.CustomId && Omnibox.IsValidSearchTemplate(CustomSearchTemplate))
                return CustomSearchTemplate;
            return (SearchEngine.BuiltIn.FirstOrDefault(e => e.Id == SearchEngineId) ?? SearchEngine.BuiltIn[0]).Template;
        }
    }
}
