namespace Nexus.Core;

public enum TabRest { Awake, LowMemory, Suspended, Discarded }

/// <param name="Idle">Time since the tab was last on screen.</param>
/// <param name="Protected">Audio, a download or typed-in text: the tab must keep running.</param>
/// <param name="Pinned">Pinned tabs are suspended but never unloaded.</param>
/// <param name="MemoryLoad">Physical memory in use on the PC, percent.</param>
public readonly record struct TabActivity(TimeSpan Idle, bool Protected, bool Pinned, uint MemoryLoad);

/// <summary>Decides how deeply a background tab may rest.</summary>
public static class SleepPolicy
{
    public static TabRest Decide(MemorySaver mode, TabActivity tab)
    {
        if (mode == MemorySaver.Off || tab.Protected) return TabRest.Awake;

        var (suspend, discard) = mode == MemorySaver.Maximum
            ? (TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(15))
            : (TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(60));

        if (tab.MemoryLoad >= 90)
        {
            suspend = TimeSpan.FromSeconds(30);
            discard = TimeSpan.FromMinutes(5);
        }

        if (tab.Idle >= discard && !tab.Pinned) return TabRest.Discarded;
        if (tab.Idle >= suspend) return TabRest.Suspended;
        return tab.Idle >= TimeSpan.FromSeconds(30) ? TabRest.LowMemory : TabRest.Awake;
    }
}
