using Nexus.Browser.Platform;

namespace Nexus.Browser;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var line = CommandLine.Parse(args);
        var profile = Path.GetFullPath(line.ProfileDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NEXUS", "Browser", "Profile"));

        // Decided before any WPF code loads, so opening a link in the running browser is instant.
        using var instance = new SingleInstance(profile);
        if (!instance.TryBecomeFirst(TimeSpan.Zero))
        {
            if (!instance.Send(args)) return 1;
            return !line.Quit || instance.TryBecomeFirst(TimeSpan.FromSeconds(20)) ? 0 : 1;
        }
        if (line.Quit) return 0;

        Native.SetCurrentProcessExplicitAppUserModelID(App.AppId);
        var app = new App(profile, line, instance);
        app.InitializeComponent();
        return app.Run();
    }
}
