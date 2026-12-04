using System.Runtime.InteropServices;

namespace Vireo.Services;

/// <summary>
/// Pins a shortcut to the taskbar. Windows offers no public way for a program to do this, so it uses the taskbar's own pinned
/// list (the same interface Firefox uses for its "pin to taskbar"). It is run in a short-lived Vireo process of its own
/// ("Vireo.exe --pin-apps"), so a Windows that changed this interface can only end that process, never the running Vireo.
/// </summary>
internal static class TaskbarPin
{
    [ComImport, Guid("0DD79AE2-D156-45D4-9EEB-3B549769E940"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPinnedList3
    {
        // The methods before Modify, in the taskbar's own order (never called here).
        void EnumObjects(); void GetPinnableInfo(); void IsPinnable(); void Resolve(); void LegacyModify(); void GetChangeCount();
        void IsPinned(); void GetPinnedItem(); void GetAppIDForPinnedItem(); void ItemChangeNotify();
        void UpdateForRemovedItemsAsNecessary(); void PinShellLink(); void GetPinnedItemForAppID();
        [PreserveSig] int Modify(IntPtr unpin, IntPtr pin, int caller);
    }

    private static readonly Guid TaskbandPin = new("90AA3A4E-1CBA-4233-B8BB-535773D48449");
    private const int CallerExplorer = 4;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ILCreateFromPathW(string path);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);

    /// <summary>Pins the shortcut at <paramref name="link"/>; true when the taskbar took it.</summary>
    public static bool Pin(string link)
    {
        if (!System.IO.File.Exists(link)) return false;
        var pidl = ILCreateFromPathW(link);
        if (pidl == IntPtr.Zero) return false;
        object? list = null;
        try
        {
            var type = Type.GetTypeFromCLSID(TaskbandPin, throwOnError: false);
            if (type is null) return false;
            list = Activator.CreateInstance(type);
            return list is IPinnedList3 pinned && pinned.Modify(IntPtr.Zero, pidl, CallerExplorer) >= 0;
        }
        catch { return false; }
        finally
        {
            if (list is not null) Marshal.ReleaseComObject(list);
            ILFree(pidl);
        }
    }
}
