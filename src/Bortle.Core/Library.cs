namespace Bortle.Core;

/// <summary>The music library: songs, playlists, and where their files live. Safe to use from any thread.</summary>
public sealed class Library
{
    sealed class Data
    {
        public List<Track> Tracks { get; set; } = [];
        public List<Playlist> Playlists { get; set; } = [];
    }

    readonly Lock gate = new();
    readonly Lock saveGate = new();
    readonly string file;
    readonly Settings settings;
    readonly Data data;
    readonly Dictionary<Guid, Track> byId = [];
    readonly Dictionary<string, Track> byPath = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised on whichever thread made the change.</summary>
    public event Action? Changed;

    public Library(string file, Settings settings)
    {
        this.file = file;
        this.settings = settings;
        data = JsonStore.Load<Data>(file);
        foreach (var t in data.Tracks) { byId[t.Id] = t; byPath[t.Path] = t; }
    }

    public string MusicFolder => settings.MusicFolder;

    public IReadOnlyList<Track> Tracks { get { lock (gate) return data.Tracks.ToArray(); } }
    public IReadOnlyList<Playlist> Playlists { get { lock (gate) return data.Playlists.ToArray(); } }
    public Track? Find(Guid id) { lock (gate) return byId.GetValueOrDefault(id); }

    public IReadOnlyList<Track> TracksOf(Playlist p)
    {
        lock (gate) return p.TrackIds.Select(id => byId.GetValueOrDefault(id)).OfType<Track>().ToArray();
    }

    public void Save()
    {
        lock (saveGate)
        {
            string json;
            lock (gate) json = JsonStore.Serialize(data);
            JsonStore.SaveText(file, json);
        }
    }

    public void NotifyChanged() => Changed?.Invoke();

    /// <summary>
    /// Adds a file. Returns the existing song if that file is already in the library.
    /// </summary>
    /// <param name="move">Move the file into the music folder instead of copying it.</param>
    /// <param name="hintPath">Original path used to guess missing tags.</param>
    public Track Import(string path, bool move = false, string? hintPath = null)
    {
        path = Path.GetFullPath(path);
        lock (gate) if (byPath.TryGetValue(path, out var known)) return known;

        var t = Tags.Read(path, hintPath);
        if ((move || settings.CopyToMusicFolder) && !IsInside(path, MusicFolder))
        {
            // Importing the same source again must not pile up "Song (2)" copies.
            var wanted = Organizer.PathFor(t, MusicFolder);
            if (!move && SameFile(path, wanted))
            {
                lock (gate) if (byPath.TryGetValue(wanted, out var known)) return known;
                t.Path = wanted;
            }
            else t.Path = Organizer.Place(path, t, MusicFolder, move);
        }
        lock (gate)
        {
            if (byPath.TryGetValue(t.Path, out var known)) return known;
            data.Tracks.Add(t);
            byId[t.Id] = t;
            byPath[t.Path] = t;
        }
        return t;
    }

    static bool SameFile(string a, string b)
    {
        var (x, y) = (new FileInfo(a), new FileInfo(b));
        if (!y.Exists || x.Length != y.Length) return false;
        using var s1 = x.OpenRead();
        using var s2 = y.OpenRead();
        return System.Security.Cryptography.SHA256.HashData(s1).AsSpan()
            .SequenceEqual(System.Security.Cryptography.SHA256.HashData(s2));
    }

    /// <summary>Writes edited tags to the file and re-files it under the right artist and album.</summary>
    public void Update(Track t)
    {
        Tags.Write(t);
        if (settings.KeepOrganized && IsInside(t.Path, MusicFolder))
        {
            var old = t.Path;
            var path = Organizer.Place(old, t, MusicFolder, move: true);
            Organizer.RemoveEmptyFolders(Path.GetDirectoryName(old)!, MusicFolder);
            lock (gate)
            {
                byPath.Remove(old);
                t.Path = path;
                byPath[path] = t;
            }
        }
        t.Size = new FileInfo(t.Path).Length;
    }

    public void Remove(IEnumerable<Track> tracks)
    {
        lock (gate)
        {
            var ids = tracks.Select(t => t.Id).ToHashSet();
            foreach (var id in ids)
                if (byId.Remove(id, out var t)) byPath.Remove(t.Path);
            data.Tracks.RemoveAll(t => ids.Contains(t.Id));
            foreach (var p in data.Playlists) p.TrackIds.RemoveAll(ids.Contains);
        }
        NotifyChanged();
    }

    public IReadOnlyList<Album> Albums() => Tracks
        .Where(t => t.Album.Length > 0)
        .GroupBy(t => Album.MakeKey(GroupingArtist(t), t.Album))
        .Select(g =>
        {
            var list = g.OrderBy(t => t.DiscNumber).ThenBy(t => t.TrackNumber).ThenBy(t => t.Title, Names.Natural).ToList();
            return new Album(GroupingArtist(list[0]), list[0].Album, list.Max(t => t.Year), list);
        })
        .OrderBy(a => a.Artist, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(a => a.Year).ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    /// <summary>Drops "feat. …" so guest appearances do not split an album without an album artist.</summary>
    public static string GroupingArtist(Track t)
    {
        if (t.AlbumArtist.Length > 0) return t.AlbumArtist;
        foreach (var marker in new[] { " feat. ", " feat ", " ft. ", " featuring ", " (feat" })
        {
            var i = t.Artist.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (i > 0) return t.Artist[..i].Trim();
        }
        return t.DisplayArtist;
    }

    public Playlist CreatePlaylist(string name, IEnumerable<Track>? tracks = null)
    {
        var p = new Playlist { Name = name, TrackIds = tracks?.Select(t => t.Id).ToList() ?? [] };
        lock (gate) data.Playlists.Add(p);
        NotifyChanged();
        return p;
    }

    public void EditPlaylist(Playlist p, Action<Playlist> edit)
    {
        lock (gate) edit(p);
        NotifyChanged();
    }

    public void DeletePlaylist(Playlist p)
    {
        lock (gate) data.Playlists.Remove(p);
        NotifyChanged();
    }

    public static bool IsInside(string path, string folder)
    {
        if (folder.Length == 0) return false;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Files music as Artist\Album\NN Title.</summary>
public static class Organizer
{
    public static string PathFor(Track t, string root)
    {
        var number = t.TrackNumber > 0
            ? (t.DiscNumber > 1 ? $"{t.DiscNumber}-" : "") + $"{t.TrackNumber:00} "
            : "";
        return Path.Combine(root,
            Names.Clean(t.Album.Length > 0 ? Library.GroupingArtist(t) : t.DisplayArtist, 60),
            Names.Clean(t.DisplayAlbum, 60),
            Names.Clean(number + (t.Title.Length > 0 ? t.Title : "Untitled"), 90) + t.Extension);
    }

    /// <summary>Copies or moves a file to its proper place, never overwriting another file.</summary>
    public static string Place(string source, Track t, string root, bool move)
    {
        var target = PathFor(t, root);
        if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase)) return source;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var stem = target[..^Path.GetExtension(target).Length];
        for (var n = 2; File.Exists(target); n++)
        {
            target = $"{stem} ({n}){Path.GetExtension(source).ToLowerInvariant()}";
            if (string.Equals(target, source, StringComparison.OrdinalIgnoreCase)) return source;
        }
        if (move) File.Move(source, target);
        else File.Copy(source, target);
        return target;
    }

    public static void RemoveEmptyFolders(string folder, string root)
    {
        try
        {
            while (Library.IsInside(folder, root) && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
                folder = Path.GetDirectoryName(folder)!;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
