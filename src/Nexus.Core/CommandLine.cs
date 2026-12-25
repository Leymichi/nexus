namespace Nexus.Core;

/// <summary>Arguments of NEXUS.exe, also what a second launch sends to the running browser.</summary>
public sealed class CommandLine
{
    public List<string> Urls { get; } = [];
    public bool Private { get; private set; }
    public bool NewWindow { get; private set; }
    /// <summary>The installer asks a running browser to save its session and close.</summary>
    public bool Quit { get; private set; }
    public string? ProfileDirectory { get; private set; }

    public static CommandLine Parse(IEnumerable<string> args, string? workingDirectory = null)
    {
        var result = new CommandLine();
        foreach (var arg in args)
        {
            switch (arg.ToLowerInvariant())
            {
                case "--private": result.Private = true; continue;
                case "--new-window": result.NewWindow = true; continue;
                case "--quit": result.Quit = true; continue;
            }
            if (arg.StartsWith("--profile-dir=", StringComparison.OrdinalIgnoreCase))
            {
                result.ProfileDirectory = arg["--profile-dir=".Length..];
                continue;
            }
            // Anything else that looks like a switch is ignored, so a link cannot smuggle one in.
            if (arg.Length == 0 || arg.StartsWith('-')) continue;

            var file = Path.Combine(workingDirectory ?? Environment.CurrentDirectory, arg);
            result.Urls.Add(!arg.Contains("://") && File.Exists(file) ? new Uri(Path.GetFullPath(file)).AbsoluteUri : arg);
        }
        return result;
    }
}
