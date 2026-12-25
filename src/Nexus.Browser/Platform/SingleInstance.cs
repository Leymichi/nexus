using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace Nexus.Browser.Platform;

/// <summary>One browser process per profile; later launches hand their arguments to it.</summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly string _name;
    private readonly Mutex _mutex;
    private bool _owned;

    public SingleInstance(string profile)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(profile.ToUpperInvariant()));
        _name = "NEXUS.Browser." + Convert.ToHexString(hash, 0, 8);
        _mutex = new Mutex(false, @"Local\" + _name);
    }

    public bool TryBecomeFirst(TimeSpan wait)
    {
        try { _owned = _mutex.WaitOne(wait); }
        catch (AbandonedMutexException) { _owned = true; } // The previous process crashed.
        return _owned;
    }

    public bool Send(string[] args)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", _name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(5000);
            Native.AllowSetForegroundWindow(-1);
            using var writer = new BinaryWriter(pipe, Encoding.UTF8);
            writer.Write(Environment.CurrentDirectory);
            writer.Write(args.Length);
            foreach (var arg in args) writer.Write(arg);
            return true;
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public async Task ListenAsync(Action<CommandLine> received)
    {
        while (true)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(_name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
                await pipe.WaitForConnectionAsync();
                var line = await Task.Run(() =>
                {
                    using var reader = new BinaryReader(pipe, Encoding.UTF8, leaveOpen: true);
                    var directory = reader.ReadString();
                    var args = new string[Math.Clamp(reader.ReadInt32(), 0, 1000)];
                    for (var i = 0; i < args.Length; i++) args[i] = reader.ReadString();
                    return CommandLine.Parse(args, directory);
                });
                received(line);
            }
            catch (IOException)
            {
                await Task.Delay(200);
            }
        }
    }

    public void Dispose()
    {
        if (_owned) _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
