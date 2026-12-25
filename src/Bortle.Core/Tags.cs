using System.Text.RegularExpressions;

namespace Bortle.Core;

/// <summary>Reads and writes the tags inside audio files.</summary>
public static partial class Tags
{
    /// <param name="hintPath">The original path (local or remote), used to guess whatever the tags leave out.</param>
    public static Track Read(string path, string? hintPath = null)
    {
        var t = new Track { Path = path, Size = new FileInfo(path).Length };
        try
        {
            using var f = TagLib.File.Create(path);
            t.Title = f.Tag.Title?.Trim() ?? "";
            t.Artist = f.Tag.JoinedPerformers?.Trim() ?? "";
            t.AlbumArtist = f.Tag.JoinedAlbumArtists?.Trim() ?? "";
            t.Album = f.Tag.Album?.Trim() ?? "";
            if (t.Album.Length == 0 && f.GetTag(TagLib.TagTypes.RiffInfo) is TagLib.Riff.InfoTag info)
                t.Album = info.GetValuesAsStrings("IPRD").FirstOrDefault()?.Trim() ?? ""; // where most programs put a WAV's album
            // WAV files have a single artist field, which TagLib reports as the album artist.
            if (t.Artist.Length == 0) (t.Artist, t.AlbumArtist) = (t.AlbumArtist, "");
            t.Genre = f.Tag.JoinedGenres?.Trim() ?? "";
            t.Year = (int)Math.Min(f.Tag.Year, 9999);
            t.TrackNumber = (int)Math.Min(f.Tag.Track, 9999);
            t.DiscNumber = (int)Math.Min(f.Tag.Disc, 999);
            t.Seconds = f.Properties?.Duration.TotalSeconds ?? 0;
            t.Bitrate = f.Properties?.AudioBitrate ?? 0;
        }
        catch (Exception e) when (IsTagError(e)) { /* unreadable tags: fall back to the names below */ }
        FillFromPath(t, hintPath ?? path);
        return t;
    }

    // TagLib throws a wide range of exception types on damaged files.
    static bool IsTagError(Exception e) => e is not OutOfMemoryException;

    /// <summary>Fills empty fields from names such as "Artist - Album\01 - Title.mp3".</summary>
    public static void FillFromPath(Track t, string path)
    {
        var parts = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var stem = parts.Length > 0 ? Path.GetFileNameWithoutExtension(parts[^1]) : "";
        var m = NumberPrefix().Match(stem);
        var name = stem;
        if (m.Success)
        {
            name = m.Groups["rest"].Value;
            if (t.TrackNumber == 0) t.TrackNumber = int.Parse(m.Groups["n"].Value);
            if (t.DiscNumber == 0 && m.Groups["d"].Success) t.DiscNumber = int.Parse(m.Groups["d"].Value);
        }

        if (t.Title.Length == 0)
        {
            var split = name.Split(" - ", 2);
            if (split.Length == 2)
            {
                if (t.Artist.Length == 0) t.Artist = split[0].Trim();
                t.Title = split[1].Trim();
            }
            else t.Title = name.Trim();
            if (t.Title.Length == 0) t.Title = stem;
        }

        // Only "Artist - Album" folders are clear enough to trust.
        if (parts.Length > 1 && t.Album.Length == 0)
        {
            var folder = parts[^2];
            if (DiscFolder().IsMatch(folder) && parts.Length > 2) folder = parts[^3];
            var split = folder.Split(" - ", 2);
            if (split.Length == 2 && !split[0].All(char.IsDigit))
            {
                t.Album = split[1].Trim();
                if (t.Artist.Length == 0) t.Artist = split[0].Trim();
            }
        }
    }

    public static void Write(Track t)
    {
        using var f = TagLib.File.Create(t.Path);
        Apply(f.Tag, t);
        f.Save();
    }

    static void Apply(TagLib.Tag tag, Track t)
    {
        tag.Title = Null(t.Title);
        tag.Performers = Many(t.Artist);
        tag.AlbumArtists = Many(t.AlbumArtist);
        tag.Album = Null(t.Album);
        tag.Genres = Many(t.Genre);
        tag.Year = (uint)Math.Max(0, t.Year);
        tag.Track = (uint)Math.Max(0, t.TrackNumber);
        tag.Disc = (uint)Math.Max(0, t.DiscNumber);
        static string? Null(string s) => s.Length == 0 ? null : s;
        static string[] Many(string s) => s.Length == 0 ? [] : [s];
    }

    static readonly string[] CoverNames = ["cover", "folder", "front", "album"];

    /// <summary>Artwork from the file itself or, failing that, from an image beside it.</summary>
    public static byte[]? ReadArtwork(string path)
    {
        try
        {
            using var f = TagLib.File.Create(path);
            var pics = f.Tag.Pictures;
            var pic = pics.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? pics.FirstOrDefault();
            if (pic?.Data is { Count: > 0 } data) return data.Data;
        }
        catch (Exception e) when (IsTagError(e)) { }
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (dir == null || !Directory.Exists(dir)) return null;
            foreach (var name in CoverNames)
                foreach (var ext in new[] { ".jpg", ".jpeg", ".png" })
                {
                    var file = Path.Combine(dir, name + ext);
                    if (File.Exists(file)) return File.ReadAllBytes(file);
                }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    public static void WriteArtwork(string path, byte[]? image)
    {
        using var f = TagLib.File.Create(path);
        f.Tag.Pictures = image == null ? [] : [Cover(image)];
        f.Save();
    }

    static TagLib.Picture Cover(byte[] image) => new(new TagLib.ByteVector(image))
    {
        Type = TagLib.PictureType.FrontCover,
        MimeType = image.Length > 3 && image[0] == 0x89 && image[1] == 0x50 ? "image/png" : "image/jpeg",
        Description = "",
    };

    /// <summary>
    /// Rewrites an MP3 with the tags players understand most widely: ID3v1 plus ID3v2.3
    /// with UTF-16 text and, optionally, one small JPEG cover.
    /// </summary>
    public static void WriteCompatible(string mp3Path, Track t, byte[]? smallJpeg)
    {
        using (var strip = TagLib.File.Create(mp3Path, "audio/mpeg", TagLib.ReadStyle.None))
        {
            strip.RemoveTags(TagLib.TagTypes.AllTags);
            strip.Save();
        }
        using var f = TagLib.File.Create(mp3Path, "audio/mpeg", TagLib.ReadStyle.None);
        var v2 = (TagLib.Id3v2.Tag)f.GetTag(TagLib.TagTypes.Id3v2, true);
        f.GetTag(TagLib.TagTypes.Id3v1, true);
        Apply(f.Tag, t);
        v2.Version = 3;
        foreach (var frame in v2.GetFrames<TagLib.Id3v2.TextInformationFrame>())
            frame.TextEncoding = frame.Text.All(s => s.All(char.IsAscii)) ? TagLib.StringType.Latin1 : TagLib.StringType.UTF16;
        if (smallJpeg != null)
        {
            var cover = new TagLib.Id3v2.AttachmentFrame(Cover(smallJpeg)) { TextEncoding = TagLib.StringType.Latin1 };
            v2.AddFrame(cover);
        }
        f.Save();
    }

    [GeneratedRegex(@"^\s*[\[(]?(?:(?<d>\d)[-.](?=\d\d))?(?<n>\d{1,3})(?:[\])]\s*[-.]?\s*|\s*[-._]\s*|\s+)(?<rest>\S.*)$")]
    private static partial Regex NumberPrefix();

    [GeneratedRegex(@"^(cd|dis[ck])\s*\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex DiscFolder();
}
