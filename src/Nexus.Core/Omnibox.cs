using System.Net;
using System.Text.RegularExpressions;

namespace Nexus.Core;

/// <summary>Where the text typed into the address bar leads.</summary>
/// <param name="Url">Address to open.</param>
/// <param name="IsSearch">True when the text was sent to the search engine.</param>
/// <param name="HttpFallback">Plain-HTTP address to try if the guessed HTTPS one cannot be reached.</param>
public sealed record OmniboxResult(string Url, bool IsSearch, string? HttpFallback = null);

public static partial class Omnibox
{
    private static readonly string[] KnownSchemes =
        ["http", "https", "file", "about", "edge", "data", "blob", "view-source", "nexus", "mailto", "tel"];

    public static OmniboxResult Resolve(string input, string searchTemplate)
    {
        var text = input.Trim();
        if (text.Length == 0) return new OmniboxResult(InternalPages.NewTab, false);

        if (IsWindowsPath(text)) return new OmniboxResult(new Uri(text).AbsoluteUri, false);

        var colon = text.IndexOf(':');
        if (colon > 0 && KnownSchemes.Contains(text[..colon], StringComparer.OrdinalIgnoreCase))
            return new OmniboxResult(text, false);

        if (!text.Any(char.IsWhiteSpace) && TryAsHost(text, out var isLocal))
        {
            return isLocal
                ? new OmniboxResult("http://" + text, false)
                : new OmniboxResult("https://" + text, false, "http://" + text);
        }

        return new OmniboxResult(SearchUrl(text, searchTemplate), true);
    }

    public static string SearchUrl(string query, string template) =>
        template.Replace("%s", Uri.EscapeDataString(query), StringComparison.Ordinal);

    public static bool IsValidSearchTemplate(string template) =>
        template.Contains("%s", StringComparison.Ordinal)
        && Uri.TryCreate(template.Replace("%s", "x"), UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https";

    /// <summary>Shortens an address for display while the address bar is not being edited.</summary>
    public static string Display(string url)
    {
        if (url == InternalPages.NewTab || url == "about:blank") return "";
        url = EncodedLetters().Replace(url, DecodeLetters);
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return url;
        var rest = url[8..];
        return rest.EndsWith('/') && rest.IndexOf('/') == rest.Length - 1 ? rest[..^1] : rest;
    }

    [GeneratedRegex("(%[89A-Fa-f][0-9A-Fa-f])+")]
    private static partial Regex EncodedLetters();

    /// <summary>Makes "%D0%BA%D1%96%D1%82" readable. Only letters: anything else could disguise the address.</summary>
    private static string DecodeLetters(Match encoded)
    {
        var text = Uri.UnescapeDataString(encoded.Value);
        return text.All(char.IsLetter) ? text : encoded.Value;
    }

    public static string HostOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.Host : "";

    private static bool IsWindowsPath(string text) =>
        (text.Length >= 3 && char.IsAsciiLetter(text[0]) && text[1] == ':' && text[2] is '\\' or '/' && OperatingSystem.IsWindows())
        || (text.StartsWith(@"\\", StringComparison.Ordinal) && text.Length > 2 && OperatingSystem.IsWindows());

    private static bool TryAsHost(string text, out bool isLocal)
    {
        isLocal = false;
        var end = text.IndexOfAny(['/', '?', '#']);
        var authority = end < 0 ? text : text[..end];
        if (authority.Length == 0 || authority.Contains('@')) return false;

        if (authority.StartsWith('['))
        {
            var close = authority.IndexOf(']');
            isLocal = close > 0 && IPAddress.TryParse(authority[1..close], out _);
            return isLocal;
        }

        var host = authority;
        var hasPort = false;
        var colon = authority.IndexOf(':');
        if (colon >= 0)
        {
            if (!ushort.TryParse(authority[(colon + 1)..], out _)) return false;
            host = authority[..colon];
            hasPort = true;
        }

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            isLocal = true;
            return true;
        }

        // "1.5" parses as an IPv4 address, so require all four parts.
        if (host.Split('.').Length == 4 && IPAddress.TryParse(host, out _))
        {
            isLocal = true;
            return true;
        }

        if (Uri.CheckHostName(host) != UriHostNameType.Dns) return false;
        var labels = host.TrimEnd('.').Split('.');
        if (labels.Length == 1)
        {
            // A bare word is a search unless a port or a trailing slash says it is a machine name.
            isLocal = hasPort || end == text.Length - 1;
            return isLocal;
        }

        var tld = labels[^1];
        return tld.Length >= 2 && tld.All(c => char.IsLetter(c) || c == '-' || (tld.StartsWith("xn--") && char.IsDigit(c)));
    }
}

public static class InternalPages
{
    public const string Scheme = "nexus://";
    public const string NewTab = "nexus://newtab";
    public const string Settings = "nexus://settings";
    public const string History = "nexus://history";
    public const string Bookmarks = "nexus://bookmarks";
    public const string Downloads = "nexus://downloads";

    public static bool IsInternal(string url) => url.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string url)
    {
        var value = url.Trim().TrimEnd('/').ToLowerInvariant();
        return value is Settings or History or Bookmarks or Downloads ? value : NewTab;
    }

    public static string TitleOf(string url) => Normalize(url) switch
    {
        Settings => "Налаштування",
        History => "Історія",
        Bookmarks => "Закладки",
        Downloads => "Завантаження",
        _ => "Нова вкладка",
    };
}
