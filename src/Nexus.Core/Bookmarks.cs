using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Nexus.Core;

public sealed class Bookmark
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Folder name; empty means the bookmark sits directly on the bar.</summary>
    public string Folder { get; set; } = "";
    public DateTime Added { get; set; }
}

public sealed class BookmarkStore
{
    private readonly string _path;

    public BookmarkStore(string path)
    {
        _path = path;
        Items = JsonStore.Load(path, NexusJson.Default.ListBookmark);
    }

    public List<Bookmark> Items { get; }
    public event Action? Changed;

    public IEnumerable<string> Folders =>
        Items.Select(b => b.Folder).Where(f => f.Length > 0).Distinct().Order(StringComparer.CurrentCulture);

    public Bookmark? Find(string url) => Items.Find(b => b.Url == url);

    public Bookmark Add(string url, string title, string folder = "")
    {
        if (Find(url) is { } existing) return existing;
        var bookmark = new Bookmark { Url = url, Title = title.Length > 0 ? title : url, Folder = folder.Trim(), Added = DateTime.UtcNow };
        Items.Add(bookmark);
        Save();
        return bookmark;
    }

    public void Remove(Bookmark bookmark)
    {
        if (Items.Remove(bookmark)) Save();
    }

    public int Import(IEnumerable<Bookmark> bookmarks)
    {
        var known = Items.Select(b => b.Url).ToHashSet();
        var added = bookmarks.Where(b => known.Add(b.Url)).ToList();
        if (added.Count == 0) return 0;
        Items.AddRange(added);
        Save();
        return added.Count;
    }

    public void Save()
    {
        JsonStore.Save(_path, Items, NexusJson.Default.ListBookmark);
        Changed?.Invoke();
    }
}

/// <summary>The HTML bookmark file that Chrome, Edge, Firefox and Opera all export.</summary>
public static partial class BookmarkFile
{
    [GeneratedRegex("""<h3(?<attr>[^>]*)>(?<folder>.*?)</h3>|<a\s(?<link>[^>]*)>(?<title>.*?)</a>|(?<close></dl>)|(?<open><dl>)""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Token();

    [GeneratedRegex("""href\s*=\s*"(?<url>[^"]*)"|add_date\s*=\s*"(?<date>\d+)""", RegexOptions.IgnoreCase)]
    private static partial Regex Attribute();

    public static List<Bookmark> Parse(string html)
    {
        var result = new List<Bookmark>();
        var folders = new Stack<string>();
        var pending = "";
        foreach (Match token in Token().Matches(html))
        {
            if (token.Groups["folder"].Success)
            {
                // The browser's own toolbar folder is the bar itself, not a folder on it.
                pending = token.Groups["attr"].Value.Contains("PERSONAL_TOOLBAR_FOLDER", StringComparison.OrdinalIgnoreCase)
                    ? "" : WebUtility.HtmlDecode(token.Groups["folder"].Value).Trim();
            }
            else if (token.Groups["open"].Success)
            {
                folders.Push(pending);
                pending = "";
            }
            else if (token.Groups["close"].Success)
            {
                if (folders.Count > 0) folders.Pop();
            }
            else
            {
                string url = "";
                var added = DateTime.UtcNow;
                foreach (Match attribute in Attribute().Matches(token.Groups["link"].Value))
                {
                    if (attribute.Groups["url"].Success) url = WebUtility.HtmlDecode(attribute.Groups["url"].Value);
                    else if (long.TryParse(attribute.Groups["date"].Value, out var seconds) && seconds is > 0 and < 253402300799)
                        added = DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
                }
                if (Omnibox.HostOf(url).Length == 0) continue;
                var title = WebUtility.HtmlDecode(token.Groups["title"].Value).Trim();
                result.Add(new Bookmark
                {
                    Url = url,
                    Title = title.Length > 0 ? title : url,
                    Folder = folders.FirstOrDefault(f => f.Length > 0) ?? "",
                    Added = added,
                });
            }
        }
        return result;
    }

    public static string Write(IEnumerable<Bookmark> bookmarks)
    {
        var html = new StringBuilder("""
            <!DOCTYPE NETSCAPE-Bookmark-file-1>
            <META HTTP-EQUIV="Content-Type" CONTENT="text/html; charset=UTF-8">
            <TITLE>Bookmarks</TITLE>
            <H1>Bookmarks</H1>
            <DL><p>

            """);
        foreach (var group in bookmarks.GroupBy(b => b.Folder).OrderBy(g => g.Key))
        {
            if (group.Key.Length > 0) html.AppendLine($"<DT><H3>{WebUtility.HtmlEncode(group.Key)}</H3>\n<DL><p>");
            foreach (var b in group)
            {
                var date = new DateTimeOffset(b.Added.ToUniversalTime()).ToUnixTimeSeconds();
                html.AppendLine($"<DT><A HREF=\"{WebUtility.HtmlEncode(b.Url)}\" ADD_DATE=\"{date}\">{WebUtility.HtmlEncode(b.Title)}</A>");
            }
            if (group.Key.Length > 0) html.AppendLine("</DL><p>");
        }
        return html.AppendLine("</DL><p>").ToString();
    }
}
