using System.Diagnostics;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;

namespace Nexus.UiTests;

/// <summary>One browser on a throw-away profile.</summary>
public sealed class Session : IDisposable
{
    private readonly UIA3Automation _automation = new();
    private static readonly string Shots = Environment.GetEnvironmentVariable("NEXUS_SCREENSHOTS") ?? Path.Combine(Path.GetTempPath(), "nexus-shots");
    public static readonly string Exe = Environment.GetEnvironmentVariable("NEXUS_EXE") ?? throw new InvalidOperationException("Set NEXUS_EXE");

    public string Profile { get; } = Directory.CreateTempSubdirectory("nexus-ui").FullName;
    public TestSite Site { get; } = new();
    public Process Process { get; private set; } = null!;
    public Window Window { get; private set; } = null!;

    public Session(Action<BrowserSettings>? configure = null, params string[] args)
    {
        var settings = new BrowserSettings { DownloadFolder = Directory.CreateDirectory(Path.Combine(Profile, "Files")).FullName };
        configure?.Invoke(settings);
        JsonStore.Save(Path.Combine(Profile, "settings.json"), settings, NexusJson.Default.BrowserSettings);
        Start(args);
    }

    public TimeSpan Start(params string[] args)
    {
        var watch = Stopwatch.StartNew();
        Process = Process.Start(Exe, ["--profile-dir=" + Profile, .. args]);
        Window = Until(() => Windows().FirstOrDefault(), "browser window");
        return watch.Elapsed;
    }

    public int RunAgain(params string[] args)
    {
        using var second = Process.Start(Exe, ["--profile-dir=" + Profile, .. args]);
        Assert.True(second.WaitForExit(30_000), "second launch did not end");
        return second.ExitCode;
    }

    public List<Window> Windows() => _automation.GetDesktop()
        .FindAllChildren(c => c.ByProcessId(Process.Id).And(c.ByControlType(ControlType.Window)))
        .Where(w => w.Properties.Name.ValueOrDefault?.Contains("NEXUS") == true).Select(w => w.AsWindow()).ToList();

    public static T Until<T>(Func<T?> probe, string what, int seconds = 20)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            try { if (probe() is { } value && value is not false) return value; }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or FlaUI.Core.Exceptions.PropertyNotSupportedException or TimeoutException) { }
            if (watch.Elapsed.TotalSeconds > seconds)
            {
                Shot("failed-" + TestContext.Current.TestMethod?.MethodName);
                Assert.Fail($"Timed out waiting for: {what}");
            }
            Thread.Sleep(100);
        }
    }

    public AutomationElement Named(string name) => Until(() => Window.FindFirstDescendant(c => c.ByName(name)), name);
    public AutomationElement? FindOnDesktop(params string[] names) => names
        .Select(n => _automation.GetDesktop().FindFirstDescendant(c => c.ByName(n).And(c.ByControlType(ControlType.Button)))).FirstOrDefault(e => e is not null);
    public bool Has(string name) => Window.FindFirstDescendant(c => c.ByName(name)) is { IsOffscreen: false };
    public TextBox Box(string id) => Until(() => Window.FindFirstDescendant(c => c.ByAutomationId(id)), id).AsTextBox();
    public string[] TabTitles() => Window.FindFirstDescendant(c => c.ByAutomationId("Tabs"))!
        .FindAllChildren(c => c.ByControlType(ControlType.ListItem)).Select(t => t.Name).ToArray();
    public void WaitTitle(string text) => Until(() => Window.Title.Contains(text), $"title '{text}'");
    public void WaitRequest(string path) => Until(() => Site.Requests.Contains(path), $"request {path}");

    public void Go(string address)
    {
        Press(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_L);
        Until(() => Box("Address").Properties.HasKeyboardFocus.Value, "address bar focus");
        Keyboard.Type(address);
        Keyboard.Press(VirtualKeyShort.RETURN);
    }

    /// <summary>Presses keys together, holding each long enough to be seen as a real press.</summary>
    public void Press(params VirtualKeyShort[] keys)
    {
        foreach (var key in keys) { Keyboard.Press(key); Thread.Sleep(30); }
        foreach (var key in keys.Reverse()) { Keyboard.Release(key); Thread.Sleep(30); }
        Thread.Sleep(150);
    }

    public static void Shot(string name)
    {
        Directory.CreateDirectory(Shots);
        Thread.Sleep(500);
        Capture.Screen().ToFile(Path.Combine(Shots, name + ".png"));
    }

    public void Quit()
    {
        Assert.Equal(0, RunAgain("--quit"));
        Assert.True(Process.WaitForExit(10_000));
    }

    public void Dispose()
    {
        if (!Process.HasExited) { Process.Kill(entireProcessTree: true); Process.WaitForExit(); }
        var log = Path.Combine(Profile, "errors.log");
        if (File.Exists(log)) TestContext.Current.TestOutputHelper?.WriteLine(File.ReadAllText(log));
        Site.Dispose();
        _automation.Dispose();
    }
}

[Collection("desktop")]
public class BrowserTests
{
    private const VirtualKeyShort Ctrl = VirtualKeyShort.CONTROL, Shift = VirtualKeyShort.SHIFT;

    [Fact]
    public void Opens_pages_and_keeps_them_across_restarts()
    {
        using var s = new Session(x => x.Startup = StartupMode.RestoreSession);
        Session.Shot("01-new-tab");
        s.Go(s.Site.Root + "one");
        s.WaitTitle("Перша сторінка");
        Session.Shot("02-page");

        // The page has the focus, takes plain keys and can open a window it stays connected to.
        s.WaitRequest("/report/focus");
        s.Press(VirtualKeyShort.KEY_O);
        s.WaitRequest("/report/opener-true");
        s.WaitTitle("Друга сторінка");
        Assert.Equal(["Перша сторінка", "Друга сторінка"], s.TabTitles());

        s.Press(Ctrl, VirtualKeyShort.KEY_W);
        s.WaitTitle("Перша сторінка");
        s.Press(Ctrl, Shift, VirtualKeyShort.KEY_T);
        s.WaitTitle("Друга сторінка");

        s.Quit();
        s.Start();
        s.WaitTitle("Друга сторінка");
        Assert.Equal(["Перша сторінка", "Друга сторінка"], s.TabTitles());
        s.Quit();
    }

    [Fact]
    public void Finds_text_unless_the_page_has_its_own_search()
    {
        using var s = new Session();
        s.Go(s.Site.Root + "one");
        s.WaitRequest("/report/focus");
        s.WaitTitle("Перша сторінка");
        s.Press(Ctrl, VirtualKeyShort.KEY_F);
        Session.Until(() => s.Box("FindText").Properties.HasKeyboardFocus.Value, "find bar");
        Keyboard.Type("кіт");
        Session.Until(() => s.Window.FindFirstDescendant(c => c.ByAutomationId("FindCount"))?.Name == "1 з 3", "3 matches");
        s.Press(VirtualKeyShort.F3);
        Session.Until(() => s.Window.FindFirstDescendant(c => c.ByAutomationId("FindCount"))?.Name == "2 з 3", "second match");
        Session.Shot("03-find");
        s.Press(VirtualKeyShort.ESCAPE);

        s.Go(s.Site.Root + "keys");
        s.WaitTitle("Редактор");
        Thread.Sleep(500);
        s.Press(Ctrl, VirtualKeyShort.KEY_F);
        s.WaitRequest("/report/own-find");
        Assert.Null(s.Window.FindFirstDescendant(c => c.ByAutomationId("FindText")));
    }

    [Fact]
    public void Downloads_into_the_chosen_folder()
    {
        using var s = new Session();
        s.Go(s.Site.Root + "one");
        s.WaitRequest("/report/focus");
        s.Press(VirtualKeyShort.KEY_L);
        var file = Path.Combine(s.Profile, "Files", "nexus-test.bin");
        Session.Until(() => File.Exists(file) && new FileInfo(file).Length == 300_000, "downloaded file");
        Session.Shot("04-download");
        s.Press(Ctrl, VirtualKeyShort.KEY_J);
        s.WaitTitle("Завантаження");
        s.Named("nexus-test.bin");
        Session.Shot("05-downloads-page");
    }

    [Fact]
    public void Full_screen_covers_the_taskbar_and_returns()
    {
        using var s = new Session();
        s.Go(s.Site.Root + "one");
        s.WaitRequest("/report/focus");
        var before = s.Window.BoundingRectangle;
        var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        foreach (var (key, leave) in new[] { (VirtualKeyShort.F11, VirtualKeyShort.F11), (VirtualKeyShort.KEY_V, VirtualKeyShort.ESCAPE) })
        {
            s.Press(key);
            Session.Until(() => s.Window.BoundingRectangle == screen, $"full screen {screen}, got {s.Window.BoundingRectangle}");
            Session.Shot("06-full-screen-" + key);
            s.Press(leave);
            Session.Until(() => s.Window.BoundingRectangle == before, $"window back at {before}");
        }
        s.Named("Розгорнути").Click();
        Session.Until(() => s.Window.Patterns.Window.Pattern.WindowVisualState.Value == WindowVisualState.Maximized, "maximized");
        Session.Shot("07-maximized");
    }

    [Fact]
    public void Second_launch_opens_links_in_the_running_browser()
    {
        using var s = new Session();
        s.RunAgain(s.Site.Root + "one");
        s.WaitTitle("Перша сторінка");
        s.RunAgain(s.Site.Root + "two");
        s.WaitTitle("Друга сторінка");
        Assert.Equal(2, s.TabTitles().Length);
        s.RunAgain("--private", s.Site.Root + "keys");
        var secret = Session.Until(() => s.Windows().FirstOrDefault(w => w.Title.Contains("приватне")), "private window");
        Session.Until(() => secret.Title.Contains("Редактор"), "private page");
        Session.Until(() => !secret.FindFirstDescendant(c => c.ByAutomationId("Address"))!.Properties.HasKeyboardFocus.Value, "focus in the private page");
        Session.Shot("08-private");
        s.Quit();
        Assert.DoesNotContain("/keys", File.ReadAllText(Path.Combine(s.Profile, "history.jsonl")));
        Assert.DoesNotContain("/keys", File.ReadAllText(Path.Combine(s.Profile, "session.json")));
    }

    [Fact]
    public void Remembers_bookmarks_and_settings()
    {
        using var s = new Session();
        s.Go(s.Site.Root + "one");
        s.WaitRequest("/report/focus");
        s.WaitTitle("Перша сторінка");
        s.Press(Ctrl, VirtualKeyShort.KEY_D);
        Session.Until(() => File.Exists(Path.Combine(s.Profile, "bookmarks.json")), "saved bookmark");
        s.Go("nexus://settings");
        s.WaitTitle("Налаштування");
        Session.Shot("09-settings-light");
        var theme = s.Named("Тема").AsComboBox();
        theme.Select("Темна");
        Session.Until(() => JsonStore.Load(Path.Combine(s.Profile, "settings.json"), NexusJson.Default.BrowserSettings).Theme == AppTheme.Dark, "saved theme");
        Thread.Sleep(300);
        Session.Shot("10-settings-dark");
        s.Press(Ctrl, VirtualKeyShort.KEY_H);
        s.WaitTitle("Історія");
        Session.Shot("11-history-dark");
        s.Named("Меню").Click();
        Session.Shot("12-menu-dark");
        s.Press(VirtualKeyShort.ESCAPE);
        s.Press(Ctrl, VirtualKeyShort.KEY_T);
        Session.Shot("13-new-tab-dark");
        Keyboard.Type("перша");
        Session.Shot("14-suggestions");
    }

    [Fact]
    public void Offers_tabs_back_after_a_crash()
    {
        using var s = new Session();
        s.Go(s.Site.Root + "one");
        s.WaitTitle("Перша сторінка");
        Session.Until(() => File.ReadAllText(Path.Combine(s.Profile, "session.json")).Contains("/one"), "saved session");
        s.Process.Kill(entireProcessTree: true);
        s.Process.WaitForExit();
        s.Start();
        s.Named("Відновити вкладки").Click();
        Session.Until(() => s.Windows().Any(w => w.Title.Contains("Перша сторінка")), "restored tab");
    }

    [Fact]
    public void Sleeping_tab_wakes_up_with_its_page()
    {
        using var s = new Session(x => x.MemorySaver = MemorySaver.Maximum);
        s.Go(s.Site.Root + "one");
        s.WaitTitle("Перша сторінка");
        s.Press(Ctrl, VirtualKeyShort.KEY_T);
        s.Go(s.Site.Root + "two");
        s.WaitTitle("Друга сторінка");
        Thread.Sleep(TimeSpan.FromSeconds(100)); // Suspended after a minute, checked every 30 seconds.
        var requests = s.Site.Requests.Count(r => r == "/one");
        Session.Shot("15-sleeping-tab");
        s.Press(Ctrl, VirtualKeyShort.KEY_1);
        s.WaitTitle("Перша сторінка");
        Thread.Sleep(500);
        s.Press(VirtualKeyShort.KEY_O);
        Session.Until(() => s.TabTitles().Length == 3, "the woken page answers keys");
        Assert.Equal(requests, s.Site.Requests.Count(r => r == "/one"));
    }

    [Fact]
    public void Shows_site_notifications_through_windows()
    {
        using var s = new Session();
        s.Go(s.Site.Root + "notify");
        s.WaitRequest("/report/focus");
        s.Press(VirtualKeyShort.KEY_N);
        // The permission prompt belongs to the engine and may be a window of its own.
        Session.Until(() => s.FindOnDesktop("Allow", "Дозволити"), "permission prompt").Click();
        s.WaitRequest("/report/permission-granted");
        s.WaitRequest("/report/notification-shown");
        Thread.Sleep(700);
        Session.Shot("16-notification");
        Assert.False(File.Exists(Path.Combine(s.Profile, "errors.log")));
    }

    [Fact]
    public void Clears_history_on_request()
    {
        using var s = new Session();
        s.Go(s.Site.Root + "one");
        s.WaitTitle("Перша сторінка");
        s.Go("nexus://settings");
        s.WaitTitle("Налаштування");
        s.Named("Очистити").Patterns.ScrollItem.PatternOrDefault?.ScrollIntoView();
        s.Window.FindFirstDescendant(c => c.ByName("Очистити").And(c.ByControlType(ControlType.Button)))!.AsButton().Invoke();
        s.Named("Готово.");
        Assert.DoesNotContain("/one", File.ReadAllText(Path.Combine(s.Profile, "history.jsonl")));
    }

    /// <summary>Needs the internet: a real site over HTTPS, found from a bare name.</summary>
    [Fact]
    public void Opens_a_real_site_securely()
    {
        using var s = new Session();
        s.Go("uk.wikipedia.org");
        s.WaitTitle("Вікіпедія");
        Session.Until(() => Directory.Exists(Path.Combine(s.Profile, "Favicons")), "site icon");
        Thread.Sleep(1500);
        Session.Shot("17-real-site");
        Assert.False(s.Has("Не захищено"));
    }

    [Fact]
    public void Measures_start_and_memory()
    {
        using var s = new Session();
        s.Quit();
        var report = new StringBuilder();
        for (var i = 0; i < 3; i++)
        {
            var time = s.Start();
            Thread.Sleep(3000);
            s.Process.Refresh();
            report.AppendLine($"window after {time.TotalMilliseconds:0} ms; new tab: {Megabytes(s.Process)} MB private, {Children(s.Process)} engine processes");
            if (i < 2) s.Quit();
        }
        s.Go(s.Site.Root + "one");
        s.WaitTitle("Перша сторінка");
        Thread.Sleep(3000);
        s.Process.Refresh();
        report.AppendLine($"one page: {Megabytes(s.Process)} MB private in NEXUS, {Children(s.Process)} engine processes");
        s.Quit();
        Session.Until(() => Children(s.Process) == 0, "engine processes ended");
        report.AppendLine("after quitting: 0 engine processes");
        File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("NEXUS_SCREENSHOTS") ?? Path.GetTempPath(), "measurements.txt"), report.ToString());

        static long Megabytes(Process p) => p.PrivateMemorySize64 / 1048576;
        static int Children(Process p) => Process.GetProcessesByName("msedgewebview2").Length;
    }
}
