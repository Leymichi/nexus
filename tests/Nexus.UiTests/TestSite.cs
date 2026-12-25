using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace Nexus.UiTests;

/// <summary>A small local site. Pages report what happened to them by requesting /report/….</summary>
public sealed class TestSite : IDisposable
{
    private readonly HttpListener _listener = new();
    public string Root { get; }
    public ConcurrentQueue<string> Requests { get; } = new();

    public TestSite()
    {
        var port = Random.Shared.Next(20000, 40000);
        Root = $"http://localhost:{port}/";
        _listener.Prefixes.Add(Root);
        _listener.Start();
        _ = ServeAsync();
    }

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception) when (!_listener.IsListening) { return; }
            var path = context.Request.Url!.AbsolutePath;
            Requests.Enqueue(path);
            var body = Encoding.UTF8.GetBytes(Page(path));
            context.Response.ContentType = "text/html; charset=utf-8";
            if (path == "/file")
            {
                body = new byte[300_000];
                context.Response.ContentType = "application/octet-stream";
                context.Response.AddHeader("Content-Disposition", "attachment; filename=\"nexus-test.bin\"");
            }
            try
            {
                context.Response.ContentLength64 = body.Length;
                await context.Response.OutputStream.WriteAsync(body);
                context.Response.Close();
            }
            catch (HttpListenerException) { }
        }
    }

    private static string Page(string path) => path switch
    {
        "/one" => """
            <title>Перша сторінка</title><body style="font:20px sans-serif">
            <h1>Перша сторінка</h1><p>кіт кіт кіт</p>
            <script>
              addEventListener('keydown', e => { if (e.code === 'KeyO') { window.open('/two') } if (e.code === 'KeyV') document.documentElement.requestFullscreen(); if (e.code === 'KeyL' && !e.ctrlKey) location = '/file' });
              const timer = setInterval(() => { if (document.hasFocus()) { clearInterval(timer); fetch('/report/focus') } }, 100);
            </script>
            """,
        "/two" => "<title>Друга сторінка</title><h1>Друга</h1><script>fetch('/report/opener-' + !!window.opener)</script>",
        "/keys" => "<title>Редактор</title><h1>Редактор</h1><script>addEventListener('keydown', e => { if (e.ctrlKey && e.code === 'KeyF') { e.preventDefault(); fetch('/report/own-find') } })</script>",
        _ => $"<title>{path}</title>",
    };

    public void Dispose() => _listener.Close();
}
