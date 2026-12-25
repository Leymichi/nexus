using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nexus.Browser.Browsing;

/// <summary>Small site icons by host, kept on disk for the bookmarks bar and the new tab page.</summary>
internal sealed class FaviconCache(string folder)
{
    private readonly Dictionary<string, ImageSource?> _memory = [];

    public ImageSource? Get(string url)
    {
        var host = Omnibox.HostOf(url);
        if (host.Length == 0) return null;
        if (_memory.TryGetValue(host, out var known)) return known;
        ImageSource? image = null;
        try
        {
            if (File.Exists(PathOf(host))) image = Decode(File.ReadAllBytes(PathOf(host)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return _memory[host] = image;
    }

    public string? FileOf(string url)
    {
        var host = Omnibox.HostOf(url);
        return host.Length > 0 && File.Exists(PathOf(host)) ? PathOf(host) : null;
    }

    public ImageSource? Store(string url, byte[] png, bool persist)
    {
        var image = Decode(png);
        var host = Omnibox.HostOf(url);
        if (image is null || host.Length == 0 || !persist) return image;
        _memory[host] = image;
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(PathOf(host), png);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return image;
    }

    public void Clear()
    {
        _memory.Clear();
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private string PathOf(string host) =>
        Path.Combine(folder, string.Concat(host.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_')) + ".png");

    private static BitmapImage? Decode(byte[] png)
    {
        if (png.Length == 0) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 32;
            image.StreamSource = new MemoryStream(png);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException) { return null; }
    }
}
