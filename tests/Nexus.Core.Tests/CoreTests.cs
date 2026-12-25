using Nexus.Core;

namespace Nexus.Core.Tests;

public class OmniboxTests
{
    private const string Template = "https://s.test/?q=%s";

    [Theory]
    [InlineData("example.com", "https://example.com")]
    [InlineData("  example.com/a?b=c#d ", "https://example.com/a?b=c#d")]
    [InlineData("українa.укр", "https://українa.укр")]
    [InlineData("example.com:8443/x", "https://example.com:8443/x")]
    [InlineData("localhost:3000", "http://localhost:3000")]
    [InlineData("192.168.0.1", "http://192.168.0.1")]
    [InlineData("[::1]:80", "http://[::1]:80")]
    [InlineData("nas/", "http://nas/")]
    [InlineData("HTTP://example.com", "HTTP://example.com")]
    [InlineData("about:blank", "about:blank")]
    [InlineData("nexus://settings", "nexus://settings")]
    [InlineData("", "nexus://newtab")]
    public void Opens_addresses(string input, string expected)
    {
        var result = Omnibox.Resolve(input, Template);
        Assert.False(result.IsSearch);
        Assert.Equal(expected, result.Url);
    }

    [Theory]
    [InlineData("погода київ")]
    [InlineData("погода")]
    [InlineData("1.5")]
    [InlineData("what is example.com")]
    [InlineData("user@example.com")]
    [InlineData("c# & c++")]
    [InlineData("note: buy milk")]
    [InlineData("javascript:alert(1)")]
    public void Searches_for_everything_else(string input)
    {
        var result = Omnibox.Resolve(input, Template);
        Assert.True(result.IsSearch);
        Assert.Equal("https://s.test/?q=" + Uri.EscapeDataString(input), result.Url);
    }

    [Fact]
    public void Guessed_https_has_http_fallback()
    {
        Assert.Equal("http://example.com", Omnibox.Resolve("example.com", Template).HttpFallback);
        Assert.Null(Omnibox.Resolve("https://example.com", Template).HttpFallback);
    }

    [Theory]
    [InlineData("https://example.com/", "example.com")]
    [InlineData("https://example.com/a/", "example.com/a/")]
    [InlineData("http://example.com/", "http://example.com/")]
    [InlineData("nexus://newtab", "")]
    [InlineData("https://a.test/%D0%BA%D1%96%D1%82_1%2F", "a.test/кіт_1%2F")]
    [InlineData("https://a.test/%E2%80%AE%FF", "a.test/%E2%80%AE%FF")]
    public void Shortens_for_display(string url, string expected) => Assert.Equal(expected, Omnibox.Display(url));

    [Theory]
    [InlineData("https://a.test/?q=%s", true)]
    [InlineData("https://a.test/?q=", false)]
    [InlineData("javascript:%s", false)]
    public void Validates_search_template(string template, bool valid) =>
        Assert.Equal(valid, Omnibox.IsValidSearchTemplate(template));
}

public sealed class StoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("nexus").FullName;
    private string InDir(string name) => Path.Combine(_dir, name);
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Settings_survive_a_round_trip()
    {
        var settings = new BrowserSettings { Theme = AppTheme.Dark, SearchEngineId = "bing", Window = new() { Width = 900 } };
        JsonStore.Save(InDir("s.json"), settings, NexusJson.Default.BrowserSettings);
        var loaded = JsonStore.Load(InDir("s.json"), NexusJson.Default.BrowserSettings);
        Assert.Equal(AppTheme.Dark, loaded.Theme);
        Assert.Equal(900, loaded.Window!.Width);
        Assert.Contains("bing.com", loaded.SearchTemplate);
    }

    [Fact]
    public void Damaged_settings_fall_back_to_backup_then_defaults()
    {
        var path = InDir("s.json");
        JsonStore.Save(path, new BrowserSettings { SearchEngineId = "bing" }, NexusJson.Default.BrowserSettings);
        JsonStore.Save(path, new BrowserSettings { SearchEngineId = "brave" }, NexusJson.Default.BrowserSettings);
        File.WriteAllText(path, "{ broken");
        Assert.Equal("bing", JsonStore.Load(path, NexusJson.Default.BrowserSettings).SearchEngineId);
        File.WriteAllText(path + ".bak", "");
        Assert.Equal("google", JsonStore.Load(path, NexusJson.Default.BrowserSettings).SearchEngineId);
    }

    [Fact]
    public void History_persists_titles_and_skips_damaged_lines()
    {
        var path = InDir("h.jsonl");
        var time = DateTime.UtcNow;
        var store = new HistoryStore(path);
        store.Add("https://a.test/", "", time);
        store.UpdateTitle("https://a.test/", "Сайт А");
        store.Add("https://b.test/x", "B", time.AddSeconds(5));
        store.Add("nexus://settings", "no", time);
        File.AppendAllText(path, "\n{\"Url\":\"https://cut");

        var again = new HistoryStore(path);
        again.Add("https://c.test/", "C", time.AddSeconds(9));
        var entries = new HistoryStore(path).Search("", 10);
        Assert.Equal(["C", "B", "Сайт А"], entries.Select(e => e.Title));
        Assert.Single(new HistoryStore(path).Search("сайт", 10));
    }

    [Fact]
    public void History_keeps_newest_entries_and_removes_by_time()
    {
        var path = InDir("h.jsonl");
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var store = new HistoryStore(path);
        for (var i = 0; i < 10; i++) store.Add($"https://a.test/{i}", $"{i}", start.AddHours(i));
        var small = new HistoryStore(path, capacity: 4);
        Assert.Equal(["9", "8", "7", "6"], small.Search("", 99).Select(e => e.Title));
        small.RemoveSince(start.AddHours(8));
        Assert.Equal(["7", "6"], new HistoryStore(path).Search("", 99).Select(e => e.Title));
    }

    [Fact]
    public void Suggestions_prefer_the_host()
    {
        var store = new HistoryStore(InDir("h.jsonl"));
        var t = DateTime.UtcNow;
        for (var i = 0; i < 3; i++) store.Add("https://other.test/git", "x", t.AddHours(i));
        store.Add("https://www.github.com/", "GitHub", t.AddHours(4));
        Assert.Equal("https://www.github.com/", store.Suggest("git", 5)[0].Url);
        Assert.Equal("https://other.test/", store.TopSites(1, t.AddDays(-1))[0].Url);
    }

    [Fact]
    public void Bookmarks_round_trip_through_html()
    {
        var store = new BookmarkStore(InDir("b.json"));
        store.Add("https://a.test/?x=1&y=2", "A <b>");
        store.Add("https://b.test/", "Б", "Робота");
        store.Add("https://b.test/", "дубль");
        var parsed = BookmarkFile.Parse(BookmarkFile.Write(store.Items));
        Assert.Equal(2, parsed.Count);
        Assert.Contains(parsed, b => b is { Url: "https://a.test/?x=1&y=2", Title: "A <b>", Folder: "" });
        Assert.Contains(parsed, b => b is { Title: "Б", Folder: "Робота" });
        Assert.Equal(0, store.Import(parsed));
        Assert.Equal(2, new BookmarkStore(InDir("b.json")).Items.Count);
    }

    [Fact]
    public void Imports_a_chrome_export()
    {
        const string html = """
            <DL><p>
              <DT><H3 ADD_DATE="1" PERSONAL_TOOLBAR_FOLDER="true">Bookmarks bar</H3>
              <DL><p>
                <DT><A HREF="https://one.test/" ADD_DATE="1700000000" ICON="data:x">One</A>
                <DT><H3>Dev</H3>
                <DL><p><DT><A HREF="https://two.test/">Two</A></DL><p>
                <DT><A HREF="javascript:void(0)">Bad</A>
                <DT><A HREF="https://three.test/">Three</A>
              </DL><p>
            </DL><p>
            """;
        Assert.Equal(["One:", "Two:Dev", "Three:"], BookmarkFile.Parse(html).Select(b => $"{b.Title}:{b.Folder}"));
    }
}

public class PolicyTests
{
    [Theory]
    [InlineData(MemorySaver.Off, 999, false, false, 95u, TabRest.Awake)]
    [InlineData(MemorySaver.Balanced, 999, true, false, 95u, TabRest.Awake)]
    [InlineData(MemorySaver.Balanced, 1, false, false, 50u, TabRest.LowMemory)]
    [InlineData(MemorySaver.Balanced, 5, false, false, 50u, TabRest.Suspended)]
    [InlineData(MemorySaver.Balanced, 60, false, false, 50u, TabRest.Discarded)]
    [InlineData(MemorySaver.Balanced, 60, false, true, 50u, TabRest.Suspended)]
    [InlineData(MemorySaver.Balanced, 6, false, false, 95u, TabRest.Discarded)]
    [InlineData(MemorySaver.Maximum, 1, false, false, 50u, TabRest.Suspended)]
    public void Decides_rest(MemorySaver mode, int minutes, bool busy, bool pinned, uint load, TabRest expected) =>
        Assert.Equal(expected, SleepPolicy.Decide(mode, new(TimeSpan.FromMinutes(minutes), busy, pinned, load)));

    [Fact]
    public void Command_line_ignores_unknown_switches()
    {
        var line = CommandLine.Parse(["--private", "--remote-debugging-port=1", "https://a.test/", "--profile-dir=C:\\p"]);
        Assert.True(line.Private);
        Assert.Equal(["https://a.test/"], line.Urls);
        Assert.Equal("C:\\p", line.ProfileDirectory);
    }
}
