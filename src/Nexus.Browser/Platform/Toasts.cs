using System.Runtime.InteropServices;
using System.Security;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace Nexus.Browser.Platform;

/// <summary>Windows toast notifications. The installer registers the application id they appear under.</summary>
internal static class Toasts
{
    // A toast must stay referenced for its click handler to run.
    private static readonly List<ToastNotification> Live = [];

    public static bool Show(string title, string body, string source, string? imagePath, Action clicked, Action? closed = null)
    {
        try
        {
            var image = imagePath is null ? "" : $"<image placement=\"appLogoOverride\" src=\"{Escape(new Uri(imagePath).AbsoluteUri)}\"/>";
            var attribution = source.Length == 0 ? "" : $"<text placement=\"attribution\">{Escape(source)}</text>";
            var xml = new XmlDocument();
            xml.LoadXml($"<toast><visual><binding template=\"ToastGeneric\"><text>{Escape(title)}</text><text>{Escape(body)}</text>{attribution}{image}</binding></visual></toast>");

            var toast = new ToastNotification(xml) { ExpirationTime = DateTimeOffset.Now.AddDays(1) };
            var ui = App.Current.Dispatcher;
            toast.Activated += (_, _) => ui.BeginInvoke(() => { Live.Remove(toast); clicked(); });
            toast.Dismissed += (_, e) => ui.BeginInvoke(() =>
            {
                // A timed-out toast moves to the notification centre, where it can still be clicked.
                if (e.Reason == ToastDismissalReason.TimedOut) return;
                Live.Remove(toast);
                closed?.Invoke();
            });
            ToastNotificationManager.CreateToastNotifier(App.AppId).Show(toast);
            Live.Add(toast);
            if (Live.Count > 50) Live.RemoveAt(0);
            return true;
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            App.Log(e);
            return false;
        }
    }

    /// <summary>Clicks cannot be handled once the browser is closed, so nothing is left behind.</summary>
    public static void Clear()
    {
        if (Live.Count == 0) return;
        try { ToastNotificationManager.History.Clear(App.AppId); }
        catch (COMException) { }
    }

    private static string Escape(string text) =>
        SecurityElement.Escape(new string(text.Where(c => !char.IsControl(c) || c is '\n').ToArray()));
}
