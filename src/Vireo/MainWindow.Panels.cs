using Vireo.Services;

namespace Vireo;

// The panels that open in the drawer.
public partial class MainWindow
{
    private SuspensionSettings? _suspensionOverride;

    /// <summary>How long a hidden tab waits before it sleeps and before it is freed. Zero in settings means automatic.</summary>
    public SuspensionSettings Suspension
    {
        get => _suspensionOverride ?? FromSettings();
        set => _suspensionOverride = value;
    }

    private SuspensionSettings FromSettings()
    {
        var auto = SuspensionPolicy.ForMemory(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
        var sleep = _settings.SleepAfterSeconds > 0 ? TimeSpan.FromSeconds(_settings.SleepAfterSeconds) : auto.SuspendAfter;
        var free = _settings.FreeAfterMinutes > 0 ? TimeSpan.FromMinutes(_settings.FreeAfterMinutes) : auto.DiscardAfter;
        return new SuspensionSettings(sleep, free, _settings.SleepHiddenTabs);
    }

    /// <summary>Where "start with Windows" is written: Windows' Run key, or a key of their own for tests.</summary>
    internal static string AutoStartKey = AutoStart.DefaultRunKey;

    private bool SetAutoStart(bool on) => Environment.ProcessPath is { } exe && AutoStart.Set(on, exe, App.ProfileId, AutoStartKey);

    /// <summary>
    /// "Use Vireo for downloads" from the welcome page: the downloader stays in the notification area, starts with Windows,
    /// and offers copied links; off undoes all three.
    /// </summary>
    internal void UseAsDownloadManager(bool on)
    {
        _settings.DownloadManager = on;
        _settings.WatchClipboard = on;
        _settings.Commit();
        SetAutoStart(on);
        ApplyDownloadManagerChoices();
    }
}
