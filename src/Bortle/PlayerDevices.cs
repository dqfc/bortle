using System.Security.Cryptography;
using System.Text;
using Bortle.Core;
using MediaDevices;

namespace Bortle;

/// <summary>A connected player: a drive, an MTP device, or a folder the user added.</summary>
sealed class PlayerDevice
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required IPlayerStorage Storage { get; init; }
    public Action? Eject { get; init; }
    public bool AddedByHand { get; init; }
    /// <summary>Shown on the player's page when something about it needs explaining.</summary>
    public string? Note { get; init; }
}

static class PlayerDetector
{
    static readonly Lock Gate = new();
    static readonly Dictionary<string, MediaDevice> Connected = [];

    /// <summary>Slow with some devices, so call it from a background thread.</summary>
    public static List<PlayerDevice> Scan(IEnumerable<string> extraFolders)
    {
        lock (Gate)
        {
            var found = new List<PlayerDevice>();
            foreach (var d in DriveInfo.GetDrives()) Try(() => { if (FromDrive(d) is { } p) found.Add(p); });
            foreach (var f in extraFolders)
                Try(() =>
                {
                    if (Directory.Exists(f))
                        found.Add(new() { Id = "folder:" + f.ToUpperInvariant(), Name = FolderName(f), Storage = new FolderStorage(f), AddedByHand = true });
                });
            Try(() => found.AddRange(FromMtp()));
            return found;
        }
    }

    static string FolderName(string f) => Path.GetFileName(Path.TrimEndingDirectorySeparator(f)) is { Length: > 0 } n ? n : f;

    // One misbehaving device must not hide the others.
    static void Try(Action a)
    {
        try { a(); }
        catch (Exception e) when (e is not OutOfMemoryException) { Log.Write("Player detection", e); }
    }

    static PlayerDevice? FromDrive(DriveInfo d)
    {
        if (d.DriveType is not (DriveType.Removable or DriveType.Fixed)) return null;
        var root = d.RootDirectory.FullName;
        if (string.Equals(root, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase)) return null;
        var letter = root[0];
        var usb = Native.UsbProductName(letter);
        if (d.DriveType == DriveType.Fixed && usb == null) return null;
        if (!d.IsReady) return null;
        bool Has(string name) => Directory.Exists(Path.Combine(root, name));
        var rockbox = Has(".rockbox");
        var ipod = Has("iPod_Control");
        // Players with a hard disk look exactly like backup disks unless they hold a music folder.
        if (d.DriveType == DriveType.Fixed && !(rockbox || ipod || Has("Music") || Has("Android"))) return null;

        var label = d.VolumeLabel.Trim();
        var name = label.Length > 0 && !label.Equals("NO NAME", StringComparison.OrdinalIgnoreCase) ? label
            : usb is { Length: > 0 } ? usb : "Music Player";
        return new()
        {
            // The label and size too, since many players share a serial number of zero.
            Id = $"drive:{Native.VolumeSerial(root):X8}:{d.TotalSize}:{label}",
            Name = $"{name} ({letter}:)",
            Storage = new FolderStorage(root),
            Eject = () => Native.Eject(letter),
            Note = ipod && !rockbox
                ? "This iPod's built-in software only lists songs added by Apple's own apps. Songs copied by Bortle will play if the iPod runs Rockbox."
                : null,
        };
    }

    static List<PlayerDevice> FromMtp()
    {
        var result = new List<PlayerDevice>();
        var present = new HashSet<string>();
        foreach (var candidate in MediaDeviceManager.Instance.GetDevices() ?? [])
        {
            // Windows also lists ordinary USB drives here; those were found above.
            if (candidate.DeviceId.Contains("wpdbusenum", StringComparison.OrdinalIgnoreCase)) continue;
            Try(() =>
            {
                present.Add(candidate.DeviceId);
                if (!Connected.TryGetValue(candidate.DeviceId, out var device) || !device.IsConnected)
                {
                    device = candidate;
                    device.Connect();
                    Connected[device.DeviceId] = device;
                }
                var drives = device.GetDrives().Where(d => d.RootDirectory != null && d.TotalSize > 0).ToList();
                var name = new[] { device.FriendlyName, device.Model, device.Description }.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "Music Player";
                foreach (var drive in drives)
                    result.Add(new()
                    {
                        Id = $"mtp:{device.DeviceId}:{drive.Name}",
                        Name = drives.Count > 1 ? $"{name} – {Path.GetFileName(drive.RootDirectory!.FullName.TrimEnd('\\'))}" : name!,
                        Storage = new MtpStorage(device, drive.RootDirectory!.FullName),
                        Note = null,
                    });
            });
        }
        foreach (var gone in Connected.Keys.Where(k => !present.Contains(k)).ToList())
        {
            Try(Connected[gone].Dispose);
            Connected.Remove(gone);
        }
        return result;
    }
}

/// <summary>A player that speaks MTP: Android devices and many Sony, SanDisk, Creative and Samsung players.</summary>
sealed class MtpStorage(MediaDevice device, string root) : IPlayerStorage
{
    readonly string root = root.TrimEnd('\\');
    string Full(string path) => root + "\\" + path.Replace('/', '\\');

    MediaDriveInfo Drive => device.GetDrives().First(d => d.RootDirectory?.FullName.TrimEnd('\\') == root);
    public long FreeSpace => Drive.AvailableFreeSpace;
    public long TotalSpace => Drive.TotalSize;
    public bool Exists(string path) => device.FileExists(Full(path));

    public void Write(string localFile, string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var target = Full(path);
        var folder = target[..target.LastIndexOf('\\')];
        if (!device.DirectoryExists(folder)) device.CreateDirectory(folder);
        if (device.FileExists(target)) device.DeleteFile(target);
        device.UploadFile(localFile, target);
    }

    // Reading everything back over MTP would double the sync time, and the protocol already confirms each transfer.
    public void Verify(string localFile, string path, CancellationToken ct)
    {
        if ((long)device.GetFileInfo(Full(path)).Length != new FileInfo(localFile).Length)
            throw new IOException("The copy on the player is incomplete.");
    }

    public void Delete(string path)
    {
        var target = Full(path);
        if (device.FileExists(target)) device.DeleteFile(target);
        for (var dir = target[..target.LastIndexOf('\\')]; dir.Length > root.Length && device.DirectoryExists(dir); dir = dir[..dir.LastIndexOf('\\')])
        {
            if (device.EnumerateFileSystemEntries(dir).Any()) break;
            device.DeleteDirectory(dir);
        }
    }

    public IEnumerable<string> AudioFiles()
    {
        // Only music folders: listing a whole phone over MTP can take many minutes.
        foreach (var name in new[] { "Music", "MUSIC" })
        {
            var folder = root + "\\" + name;
            if (!device.DirectoryExists(folder)) continue;
            foreach (var f in device.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                if (Core.AudioFiles.IsAudio(f)) yield return f[(root.Length + 1)..].Replace('\\', '/');
            yield break;
        }
    }
}

/// <summary>Keeps the record of what was copied to each player.</summary>
static class Manifests
{
    static string PathFor(string dataFolder, PlayerDevice d) => Path.Combine(dataFolder, "Players",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(d.Id)))[..24] + ".json");

    public static PlayerManifest Load(string dataFolder, PlayerDevice d) => JsonStore.Load<PlayerManifest>(PathFor(dataFolder, d));
    public static void Save(string dataFolder, PlayerDevice d, PlayerManifest m) => JsonStore.Save(PathFor(dataFolder, d), m);
}
