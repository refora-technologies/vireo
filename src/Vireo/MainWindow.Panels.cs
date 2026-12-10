using Vireo.Services;

namespace Vireo;

// The panels that open in the drawer.
public partial class MainWindow
{
    private SuspensionSettings? _suspensionOverride;

    /// <summary>
    /// Fixed sleeping times for a test (pause after, free after): while set, the sweep uses them instead of Settings' Tab
    /// sleeping (MainWindow.Sleep.cs). Null: Tab sleeping as chosen.
    /// </summary>
    public SuspensionSettings? Suspension
    {
        get => _suspensionOverride;
        set => _suspensionOverride = value;
    }

    /// <summary>Where "start with Windows" is written: Windows' Run key, or a key of their own for tests.</summary>
    internal static string AutoStartKey = AutoStart.DefaultRunKey;

    private bool SetAutoStart(bool on) => Environment.ProcessPath is { } exe && AutoStart.Set(on, exe, "", AutoStartKey);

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
