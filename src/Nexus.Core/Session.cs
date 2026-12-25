namespace Nexus.Core;

public sealed class SessionTab
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public bool Pinned { get; set; }
}

public sealed class SessionWindow
{
    public List<SessionTab> Tabs { get; set; } = [];
    public int Selected { get; set; }
}

public sealed class SessionState
{
    /// <summary>False while the browser runs; a value of false at startup means it crashed.</summary>
    public bool CleanExit { get; set; } = true;
    public List<SessionWindow> Windows { get; set; } = [];

    public bool HasContent => Windows.Any(w => w.Tabs.Any(t => t.Url != InternalPages.NewTab));
}

public enum DownloadStatus { InProgress, Paused, Completed, Cancelled, Failed }

public sealed class DownloadRecord
{
    public string Path { get; set; } = "";
    public string Url { get; set; } = "";
    public long Size { get; set; }
    public DateTime Started { get; set; }
    public DownloadStatus Status { get; set; }
}
