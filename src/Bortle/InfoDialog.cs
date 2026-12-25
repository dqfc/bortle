using Bortle.Core;

namespace Bortle;

/// <summary>Edits the details of one song, or the shared details of several.</summary>
sealed class InfoDialog : Dialog
{
    readonly IReadOnlyList<Track> tracks;
    readonly Dictionary<TextBox, Action<Track, string>> fields = [];
    readonly HashSet<TextBox> changed = [];
    readonly PictureBox picture = new() { BorderStyle = BorderStyle.FixedSingle, SizeMode = PictureBoxSizeMode.Zoom };
    readonly CheckBox numberInOrder = new() { Text = "Number these songs in the order shown", AutoSize = true };
    byte[]? newArt;
    bool artChanged;

    public InfoDialog(IReadOnlyList<Track> tracks) : base(tracks.Count == 1 ? "Song Info" : $"Info for {Ui.Count(tracks.Count, "song")}")
    {
        this.tracks = tracks;
        Body.ColumnCount = 2;

        var form = new TableLayoutPanel { ColumnCount = 2, AutoSize = true };
        void Field(string label, Func<Track, string> get, Action<Track, string> set)
        {
            var values = tracks.Select(get).Distinct().Take(2).ToList();
            var box = new TextBox { Width = LogicalToDeviceUnits(280), Text = values.Count == 1 ? values[0] : "", PlaceholderText = values.Count > 1 ? "Mixed" : "" };
            box.TextChanged += (_, _) => changed.Add(box);
            fields[box] = set;
            form.Controls.Add(Ui.Label(label));
            form.Controls.Add(box);
        }
        static string Num(int n) => n > 0 ? n.ToString() : "";
        static int Parse(string s) => int.TryParse(s, out var n) && n is >= 0 and <= 9999 ? n : 0;
        if (tracks.Count == 1) Field("Name", t => t.Title, (t, s) => t.Title = s);
        Field("Artist", t => t.Artist, (t, s) => t.Artist = s);
        Field("Album artist", t => t.AlbumArtist, (t, s) => t.AlbumArtist = s);
        Field("Album", t => t.Album, (t, s) => t.Album = s);
        Field("Genre", t => t.Genre, (t, s) => t.Genre = s);
        Field("Year", t => Num(t.Year), (t, s) => t.Year = Parse(s));
        if (tracks.Count == 1) Field("Track number", t => Num(t.TrackNumber), (t, s) => t.TrackNumber = Parse(s));
        Field("Disc number", t => Num(t.DiscNumber), (t, s) => t.DiscNumber = Parse(s));
        if (tracks.Count > 1)
        {
            form.Controls.Add(numberInOrder);
            form.SetColumnSpan(numberInOrder, 2);
        }
        else
        {
            var t = tracks[0];
            var file = new Label { AutoSize = true, MaximumSize = new(LogicalToDeviceUnits(380), 0), ForeColor = SystemColors.GrayText, UseMnemonic = false,
                Text = $"{t.Extension.TrimStart('.').ToUpperInvariant()}, {(t.Bitrate > 0 ? $"{t.Bitrate} kbps, " : "")}{Ui.Size(t.Size)}\n{t.Path}" };
            form.Controls.Add(file);
            form.SetColumnSpan(file, 2);
        }

        var side = LogicalToDeviceUnits(180);
        picture.Size = new Size(side, side);
        var art = Tags.ReadArtwork(tracks[0].Path);
        picture.Image = Artwork.Square(art, side);
        var right = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true };
        right.Controls.Add(picture);
        right.Controls.Add(Ui.Row(Ui.Button("Choose Artwork…", ChooseArt), Ui.Button("Remove", () => SetArt(null))));
        Body.Controls.Add(form);
        Body.Controls.Add(right);
    }

    void ChooseArt()
    {
        using var d = new OpenFileDialog { Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif", Title = "Choose Artwork" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            // Stored as a reasonably sized JPEG, which every tag format accepts.
            var jpeg = new AudioConverter().SmallJpeg(File.ReadAllBytes(d.FileName), 1000);
            if (jpeg == null) Ui.Error(this, "That picture could not be read.");
            else SetArt(jpeg);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Ui.Error(this, e.Message); }
    }

    void SetArt(byte[]? image)
    {
        newArt = image;
        artChanged = true;
        var old = picture.Image;
        picture.Image = Artwork.Square(image, picture.Width);
        old?.Dispose();
    }

    public bool ArtworkChanged => artChanged;

    /// <summary>Saves the edits to the files. Returns a message for each song that failed.</summary>
    public List<string> Apply(Library library)
    {
        var errors = new List<string>();
        var values = fields.Where(f => changed.Contains(f.Key)).Select(f => (Set: f.Value, Text: f.Key.Text.Trim())).ToList();
        var number = numberInOrder.Checked;
        if (values.Count == 0 && !artChanged && !number) return errors;
        for (var i = 0; i < tracks.Count; i++)
        {
            var t = tracks[i];
            var before = (t.Title, t.Artist, t.AlbumArtist, t.Album, t.Genre, t.Year, t.TrackNumber, t.DiscNumber);
            try
            {
                foreach (var (set, text) in values) set(t, text);
                if (number) t.TrackNumber = i + 1;
                if (artChanged) Tags.WriteArtwork(t.Path, newArt);
                library.Update(t);
            }
            catch (Exception e)
            {
                (t.Title, t.Artist, t.AlbumArtist, t.Album, t.Genre, t.Year, t.TrackNumber, t.DiscNumber) = before;
                errors.Add($"{t.Title}: {e.Message}");
            }
        }
        return errors;
    }
}
