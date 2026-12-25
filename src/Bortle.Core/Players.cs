namespace Bortle.Core;

public enum FolderLayout { ArtistAlbum, AlbumOnly, SingleFolder }
public enum SyncMode { Manual, WholeLibrary, Playlists }

/// <summary>How songs are written to one player. Songs are always written as MP3.</summary>
public sealed class PlayerProfile
{
    public int Bitrate { get; set; } = 192;
    public string Folder { get; set; } = "Music";
    public FolderLayout Layout { get; set; }
    public bool SimpleNames { get; set; } = true;
    public bool Artwork { get; set; } = true;
    public bool WritePlaylists { get; set; } = true;
    public bool Verify { get; set; } = true;
    public SyncMode Mode { get; set; }
    public List<Guid> Playlists { get; set; } = [];
}

/// <summary>What Bortle has put on a player, kept on the PC so nothing extra is stored on the player.</summary>
public sealed class PlayerManifest
{
    public sealed class Entry
    {
        public string Path { get; set; } = "";
        public string Stamp { get; set; } = "";
    }

    public Dictionary<Guid, Entry> Songs { get; set; } = [];
    public List<string> PlaylistFiles { get; set; } = [];
}

/// <summary>File access on a player. Paths are relative and use '/'.</summary>
public interface IPlayerStorage
{
    long FreeSpace { get; }
    long TotalSpace { get; }
    bool Exists(string path);
    void Write(string localFile, string path, CancellationToken ct);
    /// <summary>Throws <see cref="IOException"/> if the stored copy differs from the local file.</summary>
    void Verify(string localFile, string path, CancellationToken ct);
    void Delete(string path);
    IEnumerable<string> AudioFiles();
}

/// <summary>A player that appears as a drive, or any folder standing in for one.</summary>
public sealed class FolderStorage(string root) : IPlayerStorage
{
    public string Root { get; } = Path.GetFullPath(root);

    string Full(string path)
    {
        var full = Path.GetFullPath(Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar)));
        if (!Library.IsInside(full, Root)) throw new IOException("The path is outside the player.");
        return full;
    }

    // DriveInfo wants the volume, which for an added folder is the drive that holds it.
    DriveInfo Drive => new(OperatingSystem.IsWindows() ? Path.GetPathRoot(Root)! : Root);
    public long FreeSpace => Drive.AvailableFreeSpace;
    public long TotalSpace => Drive.TotalSize;
    public bool Exists(string path) => File.Exists(Full(path));

    public void Write(string localFile, string path, CancellationToken ct)
    {
        var target = Full(path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        try
        {
            using var input = File.OpenRead(localFile);
            // Write-through and an explicit flush, so unplugging right after a sync loses nothing.
            using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.WriteThrough);
            var buffer = new byte[1 << 16];
            int n;
            while ((n = input.Read(buffer)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                output.Write(buffer, 0, n);
            }
            output.Flush(true);
        }
        catch
        {
            try { File.Delete(target); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    public void Verify(string localFile, string path, CancellationToken ct)
    {
        using var a = File.OpenRead(localFile);
        using var b = OpenUncached(Full(path));
        byte[] x = new byte[1 << 16], y = new byte[1 << 16];
        var same = a.Length == b.Length;
        while (same)
        {
            ct.ThrowIfCancellationRequested();
            var n = a.ReadAtLeast(x, x.Length, false);
            var m = b.ReadAtLeast(y, y.Length, false);
            same = n == m && x.AsSpan(0, n).SequenceEqual(y.AsSpan(0, m));
            if (n == 0) break;
        }
        if (!same) throw new IOException("The copy on the player does not match the original. Its memory may be full or damaged.");
    }

    static FileStream OpenUncached(string path)
    {
        // Opening unbuffered once makes Windows drop its cached pages, so the reads below come from the player.
        if (OperatingSystem.IsWindows())
        {
            try { new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 0, (FileOptions)0x20000000).Dispose(); }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { }
        }
        return File.OpenRead(path);
    }

    public void Delete(string path)
    {
        var full = Full(path);
        if (File.Exists(full)) File.Delete(full);
        Organizer.RemoveEmptyFolders(Path.GetDirectoryName(full)!, Root);
    }

    public IEnumerable<string> AudioFiles() =>
        Core.AudioFiles.Find(Root).Select(f => Path.GetRelativePath(Root, f).Replace('\\', '/'));

    /// <summary>
    /// Many players play files in the order they were written to the disk, not by name.
    /// This rebuilds each folder so that both orders agree. No file data is copied.
    /// </summary>
    public void FixPlayOrder(string folder)
    {
        var dir = Full(folder);
        RecoverInterrupted(dir);
        if (Directory.Exists(dir)) Reorder(dir);
    }

    const string TempSuffix = ".sorting";

    static void Reorder(string dir)
    {
        foreach (var leftover in Directory.GetDirectories(dir, "*" + TempSuffix)) RecoverInterrupted(leftover[..^TempSuffix.Length]);
        foreach (var sub in Directory.GetDirectories(dir)) Reorder(sub);
        var temp = dir + TempSuffix;
        Directory.CreateDirectory(temp);
        MoveAll(dir, temp);
        Directory.Delete(dir);
        Directory.Move(temp, dir);
    }

    // The player may have been unplugged halfway through an earlier run.
    static void RecoverInterrupted(string dir)
    {
        var temp = dir + TempSuffix;
        if (!Directory.Exists(temp)) return;
        if (!Directory.Exists(dir)) { Directory.Move(temp, dir); return; }
        MoveAll(temp, dir);
        Directory.Delete(temp);
    }

    static void MoveAll(string from, string to)
    {
        foreach (var e in Directory.GetFileSystemEntries(from).OrderBy(e => Path.GetFileName(e)!, Names.Natural))
        {
            var target = Path.Combine(to, Path.GetFileName(e));
            if (Directory.Exists(e)) Directory.Move(e, target);
            else File.Move(e, target);
        }
    }
}

/// <summary>Audio work that needs Windows, supplied by the app.</summary>
public interface IAudioConverter
{
    void ToMp3(string source, string target, int kbps, CancellationToken ct);
    /// <summary>A small baseline JPEG, or null if the image cannot be read.</summary>
    byte[]? SmallJpeg(byte[] image, int maxSize);
}

public sealed record SyncProgress(int Done, int Total, string Text);

public sealed class SyncResult
{
    public int Copied { get; set; }
    public int Skipped { get; set; }
    public int Removed { get; set; }
    public List<string> Errors { get; } = [];
}

/// <summary>Copies songs to a player in the form that player can use.</summary>
public sealed class PlayerSync(IPlayerStorage storage, PlayerProfile profile, PlayerManifest manifest, IAudioConverter converter)
{
    const int ArtSize = 300;
    const long SpaceMargin = 2 << 20;

    /// <param name="save">Called after every change so an unplugged player keeps an accurate record.</param>
    public SyncResult Copy(IEnumerable<Track> tracks, IProgress<SyncProgress>? progress, Action? save, CancellationToken ct)
    {
        var result = new SyncResult();
        // Written in listening order, because that is the order many players use.
        var list = tracks.DistinctBy(t => t.Id)
            .OrderBy(Library.GroupingArtist, Names.Natural).ThenBy(t => t.Album, Names.Natural)
            .ThenBy(t => t.DiscNumber).ThenBy(t => t.TrackNumber).ThenBy(t => t.Title, Names.Natural).ToList();
        var owners = manifest.Songs.ToDictionary(e => e.Value.Path, e => e.Key, StringComparer.OrdinalIgnoreCase);
        var tempDir = Directory.CreateTempSubdirectory("bortle").FullName;
        try
        {
            for (var i = 0; i < list.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var t = list[i];
                progress?.Report(new(i, list.Count, $"{t.Title} – {t.DisplayArtist}"));
                try
                {
                    if (!File.Exists(t.Path)) throw new FileNotFoundException("The original file is missing.");
                    var stamp = Stamp(t);
                    var old = manifest.Songs.GetValueOrDefault(t.Id);
                    var path = UniquePath(t, owners);
                    if (old != null && old.Stamp == stamp && old.Path == path && storage.Exists(path)) { result.Skipped++; continue; }

                    var ready = Prepare(t, tempDir, ct);
                    if (storage.FreeSpace < new FileInfo(ready).Length + SpaceMargin)
                    {
                        result.Errors.Add("The player is full. The remaining songs were not copied.");
                        break;
                    }
                    if (old != null)
                    {
                        // Forget it first: if the write fails, the song really is no longer there.
                        storage.Delete(old.Path);
                        manifest.Songs.Remove(t.Id);
                        owners.Remove(old.Path);
                        save?.Invoke();
                    }
                    storage.Write(ready, path, ct);
                    if (profile.Verify)
                    {
                        try { storage.Verify(ready, path, ct); }
                        catch { TryDelete(path); throw; }
                    }
                    manifest.Songs[t.Id] = new() { Path = path, Stamp = stamp };
                    owners[path] = t.Id;
                    save?.Invoke();
                    result.Copied++;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    result.Errors.Add($"{t.Title}: {e.Message}");
                    if (storage is FolderStorage f && !Directory.Exists(f.Root))
                    {
                        result.Errors.Add("The player was disconnected.");
                        break;
                    }
                }
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        progress?.Report(new(list.Count, list.Count, "Finishing"));
        return result;
    }

    /// <summary>Makes the player match the given songs. Files Bortle did not put there are left alone.</summary>
    public SyncResult Mirror(IReadOnlyList<Track> tracks, IProgress<SyncProgress>? progress, Action? save, CancellationToken ct)
    {
        var keep = tracks.Select(t => t.Id).ToHashSet();
        var removed = 0;
        var errors = new List<string>();
        foreach (var (id, entry) in manifest.Songs.Where(e => !keep.Contains(e.Key)).ToArray())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                storage.Delete(entry.Path);
                manifest.Songs.Remove(id);
                save?.Invoke();
                removed++;
            }
            catch (Exception e) when (e is not OperationCanceledException) { errors.Add($"{entry.Path}: {e.Message}"); }
        }
        var result = Copy(tracks, progress, save, ct);
        result.Removed = removed;
        result.Errors.InsertRange(0, errors);
        return result;
    }

    /// <summary>Writes M3U files listing the songs of each playlist that are on the player.</summary>
    public void WritePlaylists(IEnumerable<(string Name, IReadOnlyList<Track> Tracks)> playlists, CancellationToken ct)
    {
        foreach (var old in manifest.PlaylistFiles) TryDelete(old);
        manifest.PlaylistFiles.Clear();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folder = MusicFolder();
        foreach (var (name, tracks) in playlists)
        {
            var paths = tracks.Select(t => manifest.Songs.GetValueOrDefault(t.Id)?.Path).OfType<string>().ToList();
            if (paths.Count == 0) continue;
            var stem = Names.Clean(name, 40, profile.SimpleNames);
            var file = stem;
            for (var n = 2; !used.Add(file); n++) file = $"{stem} ({n})";
            // Relative to the playlist, with backslashes and CRLF, is what the widest range of players reads.
            var lines = paths.Select(p => (folder.Length > 0 && p.StartsWith(folder + "/") ? p[(folder.Length + 1)..] : p).Replace('/', '\\'));
            var text = string.Join("\r\n", lines) + "\r\n";
            var target = Join(folder, file + (text.All(char.IsAscii) ? ".m3u" : ".m3u8"));
            var temp = Path.GetTempFileName();
            try
            {
                File.WriteAllText(temp, text, new System.Text.UTF8Encoding(false));
                if (storage.Exists(target)) storage.Delete(target);
                storage.Write(temp, target, ct);
                manifest.PlaylistFiles.Add(target);
            }
            finally { File.Delete(temp); }
        }
    }

    string Prepare(Track t, string tempDir, CancellationToken ct)
    {
        var temp = Path.Combine(tempDir, "song.mp3");
        if (File.Exists(temp)) File.Delete(temp);
        // An MP3 is already right; encoding it again would only lose quality.
        if (t.Extension == ".mp3")
        {
            File.Copy(t.Path, temp);
            File.SetAttributes(temp, FileAttributes.Normal);
        }
        else converter.ToMp3(t.Path, temp, profile.Bitrate, ct);

        var art = profile.Artwork && Tags.ReadArtwork(t.Path) is { } image ? converter.SmallJpeg(image, ArtSize) : null;
        Tags.WriteCompatible(temp, t, art);
        return temp;
    }

    void TryDelete(string path)
    {
        try { if (storage.Exists(path)) storage.Delete(path); }
        catch (Exception) { /* the original failure is the one worth reporting */ }
    }

    // Changes whenever the copy on the player would come out different.
    string Stamp(Track t)
    {
        var info = new FileInfo(t.Path);
        var bitrate = t.Extension == ".mp3" ? 0 : profile.Bitrate;
        return $"{info.Length}|{info.LastWriteTimeUtc.Ticks}|{bitrate}|{profile.Artwork}";
    }

    string MusicFolder() => string.Join('/', profile.Folder
        .Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
        .Where(p => p is not "." and not "..").Select(p => Names.Clean(p)));

    static string Join(params string[] parts) => string.Join('/', parts.Where(p => p.Length > 0));

    string UniquePath(Track t, Dictionary<string, Guid> owners)
    {
        var simple = profile.SimpleNames;
        var max = simple ? 40 : 80;
        var number = t.TrackNumber > 0 ? (t.DiscNumber > 1 ? $"{t.DiscNumber}-" : "") + $"{t.TrackNumber:00} " : "";
        var artist = Names.Clean(Library.GroupingArtist(t), max, simple);
        var album = Names.Clean(t.DisplayAlbum, max, simple);
        var stem = profile.Layout switch
        {
            FolderLayout.ArtistAlbum => Join(MusicFolder(), artist, album, Names.Clean(number + t.Title, max + 10, simple)),
            FolderLayout.AlbumOnly => Join(MusicFolder(), Names.Clean($"{artist} - {album}", max + 10, simple), Names.Clean(number + t.Title, max + 10, simple)),
            _ => Join(MusicFolder(), Names.Clean($"{artist} - {number}{t.Title}", max + 20, simple)),
        };
        var path = stem + ".mp3";
        for (var n = 2; Taken(path); n++) path = $"{stem} ({n}).mp3";
        return path;

        // Never overwrite another song, or a file the user put there.
        bool Taken(string p) => owners.TryGetValue(p, out var owner) ? owner != t.Id : storage.Exists(p);
    }
}
