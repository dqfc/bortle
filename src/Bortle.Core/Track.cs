using System.Text.Json.Serialization;

namespace Bortle.Core;

/// <summary>One song in the library.</summary>
public sealed class Track
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Path { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string AlbumArtist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Genre { get; set; } = "";
    public int Year { get; set; }
    public int TrackNumber { get; set; }
    public int DiscNumber { get; set; }
    public double Seconds { get; set; }
    public int Bitrate { get; set; }
    public long Size { get; set; }
    public DateTime DateAdded { get; set; } = DateTime.UtcNow;
    public DateTime? LastPlayed { get; set; }
    public int PlayCount { get; set; }
    public int Rating { get; set; }

    [JsonIgnore] public string DisplayArtist => Artist.Length > 0 ? Artist : "Unknown Artist";
    [JsonIgnore] public string DisplayAlbum => Album.Length > 0 ? Album : "Unknown Album";
    [JsonIgnore] public string GroupArtist => AlbumArtist.Length > 0 ? AlbumArtist : DisplayArtist;
    [JsonIgnore] public string Extension => System.IO.Path.GetExtension(Path).ToLowerInvariant();
}

public sealed class Playlist
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public List<Guid> TrackIds { get; set; } = [];
}

public sealed record Album(string Artist, string Title, int Year, IReadOnlyList<Track> Tracks)
{
    public string Key => MakeKey(Artist, Title);
    public static string MakeKey(string artist, string title) => (artist + "\u001f" + title).ToUpperInvariant();
}

public static class AudioFiles
{
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".m4a", ".m4b", ".aac", ".wma", ".wav", ".flac", ".ogg", ".oga", ".opus", ".aif", ".aiff",
    };

    public static bool IsAudio(string path) => Extensions.Contains(System.IO.Path.GetExtension(path));

    /// <summary>Finds audio files, skipping folders that cannot be read.</summary>
    public static IEnumerable<string> Find(string root) =>
        System.IO.Directory.EnumerateFiles(root, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint,
        }).Where(f => IsAudio(f) && !System.IO.Path.GetFileName(f).StartsWith("._", StringComparison.Ordinal));
}
