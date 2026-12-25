using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Bortle;

/// <summary>The few Windows calls that .NET does not wrap.</summary>
static class Native
{
    public const int WM_DEVICECHANGE = 0x219, WM_HOTKEY = 0x312;

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr hwnd, string? app, string? id);

    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, ref HdItem l);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct HdItem
    {
        public uint Mask; public int Width; public IntPtr Text; public IntPtr Bitmap; public int TextMax;
        public int Format; public IntPtr Param; public int Image; public int Order; public uint Type; public IntPtr Filter; public uint State;
    }

    public static void ExplorerTheme(Control c)
    {
        if (c.IsHandleCreated) SetWindowTheme(c.Handle, "explorer", null);
        c.HandleCreated += (_, _) => SetWindowTheme(c.Handle, "explorer", null);
    }

    public static void ShowSortArrow(ListView list, int column, bool descending)
    {
        const int LVM_GETHEADER = 0x101F, HDM_GETITEM = 0x120B, HDM_SETITEM = 0x120C, HDF_SORTUP = 0x400, HDF_SORTDOWN = 0x200;
        if (!list.IsHandleCreated) return;
        var header = SendMessage(list.Handle, LVM_GETHEADER, 0, 0);
        for (var i = 0; i < list.Columns.Count; i++)
        {
            var item = new HdItem { Mask = 4 /* HDI_FORMAT */ };
            SendMessage(header, HDM_GETITEM, i, ref item);
            item.Format &= ~(HDF_SORTUP | HDF_SORTDOWN);
            if (i == column) item.Format |= descending ? HDF_SORTDOWN : HDF_SORTUP;
            SendMessage(header, HDM_SETITEM, i, ref item);
        }
    }

    // ---- Drives ----

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[]? input, int inSize, byte[]? output, int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumeInformation(string root, StringBuilder? name, int nameSize, out uint serial, out uint maxComponent, out uint flags, StringBuilder? fs, int fsSize);

    public static uint VolumeSerial(string root) =>
        GetVolumeInformation(root, null, 0, out var serial, out _, out _, null, 0) ? serial : 0;

    /// <summary>The product name a USB drive reports, or null if it is not on USB.</summary>
    public static string? UsbProductName(char letter)
    {
        const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x2D1400;
        const int busTypeUsb = 7;
        using var h = CreateFile($@"\\.\{letter}:", 0, FileShare.ReadWrite, 0, FileMode.Open, 0, 0);
        if (h.IsInvalid) return null;
        var o = new byte[1024];
        if (!DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, new byte[12], 12, o, o.Length, out var size, 0) || size < 32) return null;
        if (BitConverter.ToInt32(o, 28) != busTypeUsb) return null;
        string Text(int at)
        {
            var i = BitConverter.ToInt32(o, at);
            if (i <= 0 || i >= size) return "";
            var end = Array.IndexOf(o, (byte)0, i);
            return Encoding.ASCII.GetString(o, i, (end < 0 ? size : end) - i).Trim();
        }
        return $"{Text(12)} {Text(16)}".Trim();
    }

    /// <summary>Flushes, unmounts and ejects a drive. Throws if a program is still using it.</summary>
    public static void Eject(char letter)
    {
        const uint FSCTL_LOCK_VOLUME = 0x90018, FSCTL_DISMOUNT_VOLUME = 0x90020, IOCTL_STORAGE_EJECT_MEDIA = 0x2D4808;
        using var h = CreateFile($@"\\.\{letter}:", 0xC0000000, FileShare.ReadWrite, 0, FileMode.Open, 0, 0);
        if (h.IsInvalid) throw new Win32Exception();
        var locked = false;
        for (var i = 0; i < 10 && !locked; i++)
        {
            locked = DeviceIoControl(h, FSCTL_LOCK_VOLUME, null, 0, null, 0, out _, 0);
            if (!locked) Thread.Sleep(300);
        }
        if (!locked) throw new IOException("Another program is using this player. Close any windows showing its files and try again.");
        if (!DeviceIoControl(h, FSCTL_DISMOUNT_VOLUME, null, 0, null, 0, out _, 0)) throw new Win32Exception();
        // Unmounted is already safe to unplug, so a drive that cannot eject its media is fine.
        DeviceIoControl(h, IOCTL_STORAGE_EJECT_MEDIA, null, 0, null, 0, out _, 0);
    }
}
