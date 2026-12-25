using System.Globalization;
using Microsoft.Web.WebView2.Core;
using Nexus.Browser.Platform;

namespace Nexus.Browser.Browsing;

/// <summary>
/// The single WebView2 environment that all tabs share, so there is one browser process,
/// one GPU process and one network process however many tabs are open.
/// </summary>
internal sealed class Engine(string dataFolder)
{
    private Task<CoreWebView2Environment>? _environment;

    public CoreWebView2Environment? Environment =>
        _environment is { IsCompletedSuccessfully: true } ? _environment.Result : null;

    /// <summary>Starts nothing by itself: browser processes appear with the first web page.</summary>
    public Task<CoreWebView2Environment> GetAsync()
    {
        if (_environment is null or { IsFaulted: true })
        {
            _environment = CoreWebView2Environment.CreateAsync(null, dataFolder, new CoreWebView2EnvironmentOptions
            {
                Language = CultureInfo.CurrentUICulture.Name,
                ScrollBarStyle = CoreWebView2ScrollbarStyle.FluentOverlay,
                EnableTrackingPrevention = true,
                AllowSingleSignOnUsingOSPrimaryAccount = false,
            });
        }
        return _environment;
    }

    /// <summary>Forgets the environment after its browser process has crashed.</summary>
    public void Reset() => _environment = null;

    public static void Configure(CoreWebView2Profile profile)
    {
        var settings = App.Current.Settings;
        profile.PreferredColorScheme = settings.Theme switch
        {
            AppTheme.Dark => CoreWebView2PreferredColorScheme.Dark,
            AppTheme.Light => CoreWebView2PreferredColorScheme.Light,
            _ => CoreWebView2PreferredColorScheme.Auto,
        };
        profile.PreferredTrackingPreventionLevel = settings.Tracking switch
        {
            TrackingLevel.Off => CoreWebView2TrackingPreventionLevel.None,
            TrackingLevel.Basic => CoreWebView2TrackingPreventionLevel.Basic,
            TrackingLevel.Strict => CoreWebView2TrackingPreventionLevel.Strict,
            _ => CoreWebView2TrackingPreventionLevel.Balanced,
        };
        profile.IsPasswordAutosaveEnabled = settings.SavePasswords && !profile.IsInPrivateModeEnabled;
        profile.IsGeneralAutofillEnabled = settings.Autofill && !profile.IsInPrivateModeEnabled;
        profile.DefaultDownloadFolderPath =
            Directory.Exists(settings.DownloadFolder) ? settings.DownloadFolder : Native.DownloadsFolder();
    }
}
