using System.Collections.Concurrent;
using Bortle.Core;

namespace Bortle;

/// <summary>A grid of album covers with the chosen album's songs below.</summary>
sealed class AlbumView : UserControl
{
    readonly ISongActions actions;
    readonly SmoothListView grid = new() { View = View.LargeIcon, MultiSelect = true, ShowItemToolTips = true };
    readonly ImageList covers = new() { ColorDepth = ColorDepth.Depth32Bit };
    readonly SplitContainer split = new() { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2 };
    readonly SongList songs;
    // Remembered by first song and file date, so edited artwork shows up again.
    readonly ConcurrentDictionary<string, byte[]> cache = new();
    CancellationTokenSource loading = new();
    IReadOnlyList<Album> albums = [];
    bool splitSet;

    public AlbumView(ISongActions actions)
    {
        this.actions = actions;
        var size = LogicalToDeviceUnits(128);
        covers.ImageSize = new Size(size, size);
        covers.Images.Add(Artwork.Square(null, size));
        grid.LargeImageList = covers;
        songs = new SongList(actions);
        split.Panel1.Controls.Add(grid);
        split.Panel2.Controls.Add(songs);
        Controls.Add(split);
        Dock = DockStyle.Fill;

        grid.SelectedIndexChanged += (_, _) => songs.SetTracks(SelectedTracks());
        grid.ItemActivate += (_, _) => { if (SelectedTracks() is { Count: > 0 } t) actions.Play(t, t[0]); };
        grid.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete && SelectedTracks() is { Count: > 0 } t) actions.Delete(t); };
        grid.ContextMenuStrip = new ContextMenuStrip();
        grid.ContextMenuStrip.Opening += (_, e) =>
        {
            SongList.BuildMenu(grid.ContextMenuStrip, actions, SelectedTracks());
            e.Cancel = grid.ContextMenuStrip.Items.Count == 0;
        };
    }

    IReadOnlyList<Track> SelectedTracks() => grid.SelectedItems.Cast<ListViewItem>().SelectMany(i => ((Album)i.Tag!).Tracks).ToList();

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (splitSet || Height < 300) return;
        splitSet = true;
        split.SplitterDistance = Height * 6 / 10;
    }

    public void SetAlbums(IReadOnlyList<Album> list)
    {
        var same = list.Count == albums.Count && list.Zip(albums).All(p =>
            p.First.Key == p.Second.Key && p.First.Year == p.Second.Year && p.First.Tracks.SequenceEqual(p.Second.Tracks));
        albums = list;
        if (same) { songs.SetTracks(SelectedTracks()); return; }

        loading.Cancel();
        loading = new CancellationTokenSource();
        var selected = grid.SelectedItems.Cast<ListViewItem>().Select(i => ((Album)i.Tag!).Key).ToHashSet();
        grid.BeginUpdate();
        grid.Items.Clear();
        while (covers.Images.Count > 1) covers.Images.RemoveAt(covers.Images.Count - 1);
        grid.Items.AddRange(list.Select(a => new ListViewItem($"{a.Title}\n{a.Artist}", 0)
        {
            Tag = a,
            ToolTipText = $"{a.Title}\n{a.Artist}" + (a.Year > 0 ? $"\n{a.Year}" : "") + $"\n{Ui.Count(a.Tracks.Count, "song")}",
            Selected = selected.Contains(a.Key),
        }).ToArray());
        grid.EndUpdate();
        songs.SetTracks(SelectedTracks());
        if (IsHandleCreated) _ = LoadCovers(grid.Items.Cast<ListViewItem>().ToArray(), loading.Token);
    }

    public void ForgetCovers() { cache.Clear(); albums = []; }

    async Task LoadCovers(ListViewItem[] items, CancellationToken ct)
    {
        var size = covers.ImageSize.Width;
        try
        {
            foreach (var item in items)
            {
                var album = (Album)item.Tag!;
                var picture = await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    var bytes = cache.GetOrAdd(album.Key, _ => album.Tracks.Take(3).Select(t => Tags.ReadArtwork(t.Path)).FirstOrDefault(a => a != null) is { } full
                        ? new AudioConverter().SmallJpeg(full, size) ?? [] : []);
                    return bytes.Length == 0 ? null : Artwork.Square(bytes, size);
                }, ct);
                if (ct.IsCancellationRequested || IsDisposed) { picture?.Dispose(); return; }
                if (picture == null) continue;
                covers.Images.Add(picture);
                item.ImageIndex = covers.Images.Count - 1;
                picture.Dispose();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Write("Loading covers", e); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { loading.Cancel(); covers.Dispose(); }
        base.Dispose(disposing);
    }
}
