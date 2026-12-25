using Bortle.Core;

namespace Bortle;

/// <summary>What the song and album lists can ask the main window to do.</summary>
interface ISongActions
{
    void Play(IReadOnlyList<Track> list, Track first);
    void PlayNext(IReadOnlyList<Track> tracks);
    void ShowInfo(IReadOnlyList<Track> tracks);
    void Rate(IReadOnlyList<Track> tracks, int stars);
    void Delete(IReadOnlyList<Track> tracks);
    void ShowInExplorer(Track track);
    void CopyToPlayer(PlayerDevice player, IReadOnlyList<Track> tracks);
    void AddToPlaylist(Playlist playlist, IReadOnlyList<Track> tracks);
    void AddToNewPlaylist(IReadOnlyList<Track> tracks);
    IReadOnlyList<PlayerDevice> Players { get; }
    Library Library { get; }
    Track? Playing { get; }
}

/// <summary>A sortable table of songs. Rows are drawn on demand, so very large libraries stay fast.</summary>
sealed class SongList : SmoothListView
{
    static readonly string[] Headers = ["", "#", "Name", "Time", "Artist", "Album", "Genre", "Rating", "Plays", "Date Added"];
    static readonly int[] Widths = [22, 36, 230, 52, 160, 180, 100, 76, 46, 90];

    readonly ISongActions actions;
    List<Track> source = [];
    List<Track> shown = [];
    int sortColumn = -1;
    bool descending;

    /// <summary>The playlist on show, if any: enables removing and rearranging.</summary>
    public Playlist? Playlist { get; set; }
    public IReadOnlyList<Track> Shown => shown;

    public SongList(ISongActions actions)
    {
        this.actions = actions;
        VirtualMode = true;
        AllowDrop = true;
        for (var i = 0; i < Headers.Length; i++)
            Columns.Add(Headers[i], LogicalToDeviceUnits(Widths[i]), i is 1 or 3 or 8 ? HorizontalAlignment.Right : HorizontalAlignment.Left);
        RetrieveVirtualItem += (_, e) => e.Item = MakeRow(shown[e.ItemIndex]);
        SearchForVirtualItem += OnTypeToFind;
        ColumnClick += (_, e) => ClickHeader(e.Column);
        ItemActivate += (_, _) => { if (Focused1 is { } t) actions.Play(shown, t); };
        ItemDrag += (_, _) =>
        {
            var tracks = Selected;
            if (tracks.Count == 0) return;
            dragging = tracks;
            // Copy only: offering Move would let File Explorer take files out of the library.
            try { DoDragDrop(new DataObject(DataFormats.FileDrop, tracks.Select(t => t.Path).ToArray()), DragDropEffects.Copy); }
            finally { dragging = null; }
        };
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete) RemoveSelected();
            else if (e.Control && e.KeyCode == Keys.A) SelectAll();
            else return;
            e.Handled = e.SuppressKeyPress = true;
        };
        ContextMenuStrip = new ContextMenuStrip();
        ContextMenuStrip.Opening += (_, e) => { BuildMenu(ContextMenuStrip, actions, Selected, this); e.Cancel = ContextMenuStrip.Items.Count == 0; };
    }

    static IReadOnlyList<Track>? dragging;
    /// <summary>The songs being dragged inside Bortle, or null when files come from outside.</summary>
    public static IReadOnlyList<Track>? Dragged => dragging;

    public IReadOnlyList<Track> Selected => SelectedIndices.Cast<int>().Where(i => i < shown.Count).Select(i => shown[i]).ToList();
    Track? Focused1 => FocusedItem is { Index: var i } && i < shown.Count ? shown[i] : Selected.FirstOrDefault();

    public void SetTracks(IEnumerable<Track> tracks)
    {
        var keep = Selected.ToHashSet();
        source = tracks.ToList();
        shown = Sorted(source);
        BeginUpdate();
        SelectedIndices.Clear();
        VirtualListSize = shown.Count;
        if (keep.Count > 0)
            for (var i = 0; i < shown.Count; i++) if (keep.Contains(shown[i])) SelectedIndices.Add(i);
        EndUpdate();
        Invalidate();
    }

    public void SortBy(int column, bool desc)
    {
        (sortColumn, descending) = (column, desc);
        Native.ShowSortArrow(this, column, desc);
        SetTracks(source);
    }

    void ClickHeader(int column)
    {
        if (column == 0) return;
        // A third click returns to the original order, which matters for playlists.
        if (column != sortColumn) SortBy(column, column is 7 or 8 or 9);
        else if (!descending) SortBy(column, true);
        else SortBy(-1, false);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.ShowSortArrow(this, sortColumn, descending);
    }

    List<Track> Sorted(List<Track> t)
    {
        if (sortColumn < 0) return t;
        var text = StringComparer.CurrentCultureIgnoreCase;
        IOrderedEnumerable<Track> By<K>(Func<Track, K> key, IComparer<K>? c = null) => descending ? t.OrderByDescending(key, c) : t.OrderBy(key, c);
        IOrderedEnumerable<Track> InAlbum(IOrderedEnumerable<Track> q) =>
            q.ThenBy(x => x.Album, text).ThenBy(x => x.DiscNumber).ThenBy(x => x.TrackNumber).ThenBy(x => x.Title, text);
        return (sortColumn switch
        {
            1 => By(x => x.TrackNumber),
            2 => By(x => x.Title, text),
            3 => By(x => x.Seconds),
            4 => InAlbum(By(Library.GroupingArtist, text)),
            5 => InAlbum(By(x => x.Album, text)),
            6 => InAlbum(By(x => x.Genre, text).ThenBy(Library.GroupingArtist, text)),
            7 => By(x => x.Rating),
            8 => By(x => x.PlayCount),
            _ => InAlbum(By(x => x.DateAdded.Date)),
        }).ToList();
    }

    ListViewItem MakeRow(Track t) => new([
        t == actions.Playing ? "▶" : "",
        t.TrackNumber > 0 ? t.TrackNumber.ToString() : "",
        t.Title, Ui.Time(t.Seconds), t.Artist, t.Album, t.Genre,
        new string('★', Math.Clamp(t.Rating, 0, 5)),
        t.PlayCount > 0 ? t.PlayCount.ToString() : "",
        t.DateAdded.ToLocalTime().ToShortDateString(),
    ]);

    void OnTypeToFind(object? sender, SearchForVirtualItemEventArgs e)
    {
        if (!e.IsTextSearch || e.Text is not { Length: > 0 } text || shown.Count == 0) return;
        for (var n = 0; n < shown.Count; n++)
        {
            var i = (e.StartIndex + n) % shown.Count;
            if (shown[i].Title.StartsWith(text, StringComparison.CurrentCultureIgnoreCase)) { e.Index = i; return; }
        }
    }

    public void SelectAll()
    {
        BeginUpdate();
        for (var i = 0; i < shown.Count; i++) SelectedIndices.Add(i);
        EndUpdate();
    }

    void RemoveSelected()
    {
        if (Selected.Count == 0) return;
        if (Playlist is { } p) RemoveRows(p);
        else actions.Delete(Selected);
    }

    void RemoveRows(Playlist p)
    {
        // By count, so removing one copy of a repeated song leaves the others.
        var remove = Selected;
        SelectedIndices.Clear();
        actions.Library.EditPlaylist(p, x => { foreach (var t in remove) x.TrackIds.Remove(t.Id); });
    }

    // ---- Dragging songs within a playlist to rearrange them ----

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        if (Playlist != null && sortColumn < 0 && Dragged != null) e.Effect = DragDropEffects.Copy;
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        if (Playlist is not { } p || sortColumn >= 0 || Dragged is not { } moved) return;
        var at = PointToClient(new Point(e.X, e.Y));
        var before = GetItemAt(4, at.Y) is { Index: var i } && i < shown.Count ? shown[i] : null;
        if (before != null && moved.Contains(before)) return;
        actions.Library.EditPlaylist(p, x =>
        {
            foreach (var t in moved) x.TrackIds.Remove(t.Id);
            var index = before == null ? x.TrackIds.Count : x.TrackIds.IndexOf(before.Id);
            x.TrackIds.InsertRange(Math.Max(0, index), moved.Select(t => t.Id));
        });
    }

    // ---- Menu, shared with the album view ----

    public static void BuildMenu(ContextMenuStrip menu, ISongActions a, IReadOnlyList<Track> tracks, SongList? list = null)
    {
        while (menu.Items.Count > 0) menu.Items[0].Dispose();
        if (tracks.Count == 0) return;
        void Add(string text, Action act) => menu.Items.Add(text, null, (_, _) => act());

        Add("Play", () => a.Play(tracks.Count > 1 || list == null ? tracks : list.Shown, tracks[0]));
        Add("Play Next", () => a.PlayNext(tracks));
        menu.Items.Add(new ToolStripSeparator());
        Add("Get Info…", () => a.ShowInfo(tracks));
        var rating = new ToolStripMenuItem("Rating");
        for (var stars = 0; stars <= 5; stars++)
        {
            var n = stars;
            rating.DropDownItems.Add(n == 0 ? "None" : new string('★', n), null, (_, _) => a.Rate(tracks, n));
        }
        menu.Items.Add(rating);
        if (tracks.Count == 1) Add("Show in File Explorer", () => a.ShowInExplorer(tracks[0]));
        menu.Items.Add(new ToolStripSeparator());

        var lists = new ToolStripMenuItem("Add to Playlist");
        lists.DropDownItems.Add("New Playlist…", null, (_, _) => a.AddToNewPlaylist(tracks));
        if (a.Library.Playlists.Count > 0) lists.DropDownItems.Add(new ToolStripSeparator());
        foreach (var p in a.Library.Playlists) lists.DropDownItems.Add(Escape(p.Name), null, (_, _) => a.AddToPlaylist(p, tracks));
        menu.Items.Add(lists);
        if (a.Players.Count == 1) Add($"Copy to {Escape(a.Players[0].Name)}", () => a.CopyToPlayer(a.Players[0], tracks));
        else if (a.Players.Count > 1)
        {
            var players = new ToolStripMenuItem("Copy to Player");
            foreach (var p in a.Players) players.DropDownItems.Add(Escape(p.Name), null, (_, _) => a.CopyToPlayer(p, tracks));
            menu.Items.Add(players);
        }
        menu.Items.Add(new ToolStripSeparator());
        if (list?.Playlist is { } pl) Add("Remove from Playlist", () => list.RemoveRows(pl));
        Add("Delete from Library…", () => a.Delete(tracks));
    }

    static string Escape(string s) => s.Replace("&", "&&");
}
