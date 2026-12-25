using System.Text;
using System.Text.Json;

namespace Nexus.Core;

public sealed record HistoryEntry(string Url, string Title, DateTime Time);

public sealed record TopSite(string Url, string Title, int Visits);

/// <summary>
/// Browsing history as an append-only file of JSON lines. A visit costs one short append,
/// and a half-written last line after a crash is skipped on load.
/// </summary>
public sealed class HistoryStore
{
    private readonly string _path;
    private readonly int _capacity;
    private readonly Lock _lock = new();
    private List<HistoryEntry>? _entries;

    public HistoryStore(string path, int capacity = 20_000)
    {
        _path = path;
        _capacity = capacity;
    }

    private List<HistoryEntry> Entries => _entries ??= Read();

    /// <summary>Reads the file ahead of the first use; safe to call from a background thread.</summary>
    public void Preload()
    {
        lock (_lock) _ = Entries;
    }

    public void Add(string url, string title, DateTime time)
    {
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            && !url.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) return;

        lock (_lock)
        {
            // Reloading the same page is not a new visit.
            if (Entries.Count > 0 && Entries[^1].Url == url && time - Entries[^1].Time < TimeSpan.FromMinutes(1)) return;
            var entry = new HistoryEntry(url, title, time);
            Entries.Add(entry);
            Append(entry);
        }
    }

    /// <summary>Titles arrive after the visit itself, so the newest visit to the address is updated.</summary>
    public void UpdateTitle(string url, string title)
    {
        if (title.Length == 0) return;
        lock (_lock)
        {
            for (var i = Entries.Count - 1; i >= Math.Max(0, Entries.Count - 50); i--)
            {
                if (Entries[i].Url != url) continue;
                if (Entries[i].Title == title) return;
                Entries[i] = Entries[i] with { Title = title };
                Append(Entries[i]);
                return;
            }
        }
    }

    public List<HistoryEntry> Search(string query, int limit)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        lock (_lock)
        {
            return Enumerable.Reverse(Entries).Where(e => Matches(e.Url, e.Title, words)).Take(limit).ToList();
        }
    }

    /// <summary>Distinct addresses for the address bar, best match first.</summary>
    public List<TopSite> Suggest(string query, int limit)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [];
        lock (_lock)
        {
            return Entries.Where(e => Matches(e.Url, e.Title, words))
                .GroupBy(e => e.Url)
                .Select(g => (Site: new TopSite(g.Key, g.Last().Title, g.Count()),
                    HostHit: HostStartsWith(g.Key, words[0]), Last: g.Last().Time))
                .OrderByDescending(x => x.HostHit).ThenByDescending(x => x.Site.Visits).ThenByDescending(x => x.Last)
                .Take(limit).Select(x => x.Site).ToList();
        }
    }

    public List<TopSite> TopSites(int limit, DateTime since)
    {
        lock (_lock)
        {
            return Entries.Where(e => e.Time >= since && Omnibox.HostOf(e.Url).Length > 0)
                .GroupBy(e => Omnibox.HostOf(e.Url))
                .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Last().Time)
                .Take(limit)
                .Select(g =>
                {
                    var root = new Uri(g.Last().Url).GetLeftPart(UriPartial.Authority) + "/";
                    var title = g.LastOrDefault(e => e.Url == root)?.Title;
                    return new TopSite(root, string.IsNullOrEmpty(title) ? TrimWww(g.Key) : title, g.Count());
                }).ToList();
        }
    }

    public void Remove(HistoryEntry entry)
    {
        lock (_lock)
        {
            if (Entries.RemoveAll(e => e.Url == entry.Url && e.Time == entry.Time) > 0) Rewrite();
        }
    }

    public void RemoveSince(DateTime since)
    {
        lock (_lock)
        {
            if (Entries.RemoveAll(e => e.Time >= since) > 0) Rewrite();
        }
    }

    public static string TrimWww(string host) =>
        host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;

    private static bool HostStartsWith(string url, string word) =>
        TrimWww(Omnibox.HostOf(url)).StartsWith(word, StringComparison.OrdinalIgnoreCase);

    private static bool Matches(string url, string title, string[] words) =>
        words.All(w => url.Contains(w, StringComparison.OrdinalIgnoreCase)
                       || title.Contains(w, StringComparison.CurrentCultureIgnoreCase));

    private List<HistoryEntry> Read()
    {
        var byVisit = new Dictionary<(string, DateTime), int>();
        var list = new List<HistoryEntry>();
        if (!File.Exists(_path)) return list;
        var lines = 0;
        try
        {
            foreach (var line in File.ReadLines(_path))
            {
                lines++;
                HistoryEntry? entry;
                try { entry = JsonSerializer.Deserialize(line, NexusJsonLines.Default.HistoryEntry); }
                catch (JsonException) { continue; }
                if (entry?.Url is null) continue;
                entry = entry with { Title = entry.Title ?? "" };
                // A repeated visit time is a later title for the same visit.
                if (byVisit.TryGetValue((entry.Url, entry.Time), out var index)) list[index] = entry;
                else
                {
                    byVisit[(entry.Url, entry.Time)] = list.Count;
                    list.Add(entry);
                }
            }
        }
        catch (IOException) { return list; }

        var excess = list.Count - _capacity;
        if (excess > 0) list.RemoveRange(0, excess);
        if (excess > 0 || lines > list.Count * 2 + 1000)
        {
            _entries = list;
            Rewrite();
        }
        return list;
    }

    private void Append(HistoryEntry entry)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            // The leading newline keeps this entry readable even if the previous write was cut short.
            var line = "\n" + JsonSerializer.Serialize(entry, NexusJsonLines.Default.HistoryEntry);
            File.AppendAllText(_path, line, new UTF8Encoding(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // History stays in memory; browsing must not stop because the disk is full.
        }
    }

    private void Rewrite()
    {
        var temp = _path + ".tmp";
        File.WriteAllLines(temp, Entries.Select(e => JsonSerializer.Serialize(e, NexusJsonLines.Default.HistoryEntry)));
        File.Move(temp, _path, overwrite: true);
    }
}
