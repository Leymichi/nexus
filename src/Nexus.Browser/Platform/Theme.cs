using System.Windows;
using Microsoft.Win32;

namespace Nexus.Browser.Platform;

internal static class Theme
{
    public static bool IsDark { get; private set; }
    public static event Action? Changed;

    public static void Apply(AppTheme theme)
    {
        IsDark = theme switch
        {
            AppTheme.Dark => true,
            AppTheme.Light => false,
            _ => WindowsPrefersDark(),
        };
        Application.Current.Resources.MergedDictionaries[0] = Load(IsDark);
        Changed?.Invoke();
    }

    public static ResourceDictionary Load(bool dark) => new()
    {
        Source = new Uri($"pack://application:,,,/Themes/{(dark ? "Dark" : "Light")}.xaml"),
    };

    private static bool WindowsPrefersDark() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
}
