using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Nexus.Browser.Platform;

namespace Nexus.Browser.Browsing;

public sealed class DownloadItem : Observable
{
    private CoreWebView2DownloadOperation? _operation;
    private long _received;
    private DownloadStatus _status;
    private DateTime _sampleTime = DateTime.UtcNow;
    private long _sampleBytes;
    private double _speed;

    internal DownloadItem(DownloadRecord record)
    {
        Record = record;
        _status = record.Status;
        _received = record.Size;
    }

    internal DownloadItem(CoreWebView2DownloadOperation operation, string path, bool isPrivate)
    {
        Record = new DownloadRecord { Path = path, Url = operation.Uri, Started = DateTime.Now, Size = (long)(operation.TotalBytesToReceive ?? 0) };
        IsPrivate = isPrivate;
        _operation = operation;
        operation.BytesReceivedChanged += (_, _) => OnBytes();
        operation.StateChanged += (_, _) => OnState();
    }

    internal DownloadRecord Record { get; }
    internal bool IsPrivate { get; }
    internal event Action? Finished;
    internal event Action? Progressed;

    public string Name => Path.GetFileName(Record.Path);
    public string Folder => Path.GetDirectoryName(Record.Path) ?? "";
    public bool IsActive => Status is DownloadStatus.InProgress or DownloadStatus.Paused;
    public bool IsCompleted => Status == DownloadStatus.Completed;
    public bool IsPaused => Status == DownloadStatus.Paused;
    public bool CanRetry => Status is DownloadStatus.Cancelled or DownloadStatus.Failed;
    public bool IsSizeUnknown => IsActive && Record.Size <= 0;
    public double Percent => Record.Size > 0 ? Math.Min(100, _received * 100.0 / Record.Size) : 0;

    public DownloadStatus Status
    {
        get => _status;
        private set
        {
            _status = Record.Status = value;
            foreach (var name in new[] { nameof(Status), nameof(IsActive), nameof(IsCompleted), nameof(IsPaused), nameof(CanRetry), nameof(Details), nameof(IsSizeUnknown) }) Raise(name);
        }
    }

    public string Details => Status switch
    {
        DownloadStatus.Completed => File.Exists(Record.Path) ? $"{Size(Record.Size)} · {Omnibox.HostOf(Record.Url)}" : "Файл видалено або переміщено",
        DownloadStatus.Cancelled => "Скасовано",
        DownloadStatus.Failed => "Не вдалося завантажити",
        DownloadStatus.Paused => $"Призупинено · {Size(_received)}" + (Record.Size > 0 ? $" з {Size(Record.Size)}" : ""),
        _ => Size(_received) + (Record.Size > 0 ? $" з {Size(Record.Size)}" : "") + (_speed > 0 ? $" · {Size((long)_speed)}/с" : ""),
    };

    public void TogglePause()
    {
        if (_operation is null) return;
        if (IsPaused)
        {
            _operation.Resume();
            Status = DownloadStatus.InProgress;
        }
        else
        {
            _operation.Pause();
            Status = DownloadStatus.Paused;
        }
        Progressed?.Invoke();
    }

    public void Cancel() => _operation?.Cancel();

    public void Open() => Launch(Record.Path, null);

    public void ShowInFolder()
    {
        if (File.Exists(Record.Path)) Launch("explorer.exe", $"/select,\"{Record.Path}\"");
        else if (Directory.Exists(Folder)) Launch(Folder, null);
    }

    private void Launch(string target, string? arguments)
    {
        try { Process.Start(new ProcessStartInfo(target, arguments ?? "") { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException) { Raise(nameof(Details)); }
    }

    private void OnBytes()
    {
        if (_operation is null) return;
        _received = _operation.BytesReceived;
        var now = DateTime.UtcNow;
        var elapsed = (now - _sampleTime).TotalSeconds;
        // The engine reports many times a second; the window is repainted at most twice a second.
        if (elapsed < 0.5) return;
        _speed = (_received - _sampleBytes) / elapsed;
        (_sampleTime, _sampleBytes) = (now, _received);
        Raise(nameof(Percent));
        Raise(nameof(Details));
        Progressed?.Invoke();
    }

    private void OnState()
    {
        if (_operation is null || _operation.State == CoreWebView2DownloadState.InProgress) return;
        if (_operation.State == CoreWebView2DownloadState.Completed)
        {
            _received = Record.Size = _operation.BytesReceived;
            Finish(DownloadStatus.Completed);
        }
        else if (_operation.InterruptReason == CoreWebView2DownloadInterruptReason.UserPaused) return;
        else Finish(_operation.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled ? DownloadStatus.Cancelled : DownloadStatus.Failed);
    }

    internal void Finish(DownloadStatus status)
    {
        if (!IsActive) return;
        _operation = null;
        Status = status;
        Raise(nameof(Percent));
        Finished?.Invoke();
    }

    internal static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} Б",
        < 1024 * 1024 => $"{bytes / 1024.0:0} КБ",
        < 1024L * 1024 * 1024 => $"{bytes / 1048576.0:0.0} МБ",
        _ => $"{bytes / 1073741824.0:0.00} ГБ",
    };
}

internal sealed class DownloadManager
{
    private const int Kept = 200;
    private readonly string _path;

    public DownloadManager(string path)
    {
        _path = path;
        foreach (var record in JsonStore.Load(path, NexusJson.Default.ListDownloadRecord))
        {
            if (record.Status is DownloadStatus.InProgress or DownloadStatus.Paused) record.Status = DownloadStatus.Failed;
            Items.Add(new DownloadItem(record));
        }
    }

    /// <summary>Newest first.</summary>
    public ObservableCollection<DownloadItem> Items { get; } = [];
    public int ActiveCount => Items.Count(i => i.IsActive);
    public event Action? Changed;

    /// <summary>Overall progress for the taskbar button, or null when the total is unknown.</summary>
    public double? Progress
    {
        get
        {
            var active = Items.Where(i => i.IsActive).ToList();
            return active.Count == 0 || active.Any(i => i.IsSizeUnknown) ? null : active.Average(i => i.Percent) / 100;
        }
    }

    public DownloadItem Add(CoreWebView2DownloadOperation operation, string path, bool isPrivate)
    {
        var item = new DownloadItem(operation, path, isPrivate);
        Items.Insert(0, item);
        while (Items.Count > Kept && !Items[^1].IsActive) Items.RemoveAt(Items.Count - 1);
        item.Progressed += () => Changed?.Invoke();
        item.Finished += () =>
        {
            Changed?.Invoke();
            Save();
            if (item.IsCompleted && App.Current.Settings.DownloadNotifications && !App.Current.BrowserWindows.Any(w => w.IsActive))
                Toasts.Show("Завантаження завершено", item.Name, "", null, item.ShowInFolder);
        };
        Changed?.Invoke();
        return item;
    }

    public void Remove(DownloadItem item)
    {
        if (item.IsActive) item.Cancel();
        Items.Remove(item);
        Save();
        Changed?.Invoke();
    }

    public void ClearFinished()
    {
        foreach (var item in Items.Where(i => !i.IsActive).ToList()) Items.Remove(item);
        Save();
    }

    public void Save()
    {
        try
        {
            JsonStore.Save(_path, Items.Where(i => !i.IsPrivate).Select(i => i.Record).ToList(), NexusJson.Default.ListDownloadRecord);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); }
    }
}
