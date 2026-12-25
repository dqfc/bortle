using System.Collections.Concurrent;
using Bortle.Core;

namespace Bortle;

/// <summary>Searches Soulseek and downloads whole albums or single songs.</summary>
sealed class SoulseekView : UserControl
{
    readonly AppState app;
    readonly TextBox query = new() { PlaceholderText = "Artist, album or song" };
    readonly Button searchButton;
    readonly ComboBox format = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly CheckBox freeOnly = new() { Text = "Available now", AutoSize = true, Anchor = AnchorStyles.Left };
    readonly SmoothListView folders = new() { VirtualMode = true, MultiSelect = true };
    readonly SmoothListView files = new() { MultiSelect = true };
    readonly Label status = new() { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new(6), UseMnemonic = false };
    readonly SplitContainer split = new() { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
    readonly System.Windows.Forms.Timer refresh = new() { Interval = 400 };
    readonly ConcurrentQueue<RemoteFolder> incoming = new();
    readonly List<RemoteFolder> all = [];
    List<RemoteFolder> shown = [];
    CancellationTokenSource? searching;
    int sortColumn = -1;
    bool descending, splitSet;

    /// <summary>Signs in, asking for account details if needed.</summary>
    public required Func<Task> SignIn { get; init; }

    public SoulseekView(AppState app)
    {
        this.app = app;
        Dock = DockStyle.Fill;
        BackColor = SystemColors.Window;
        int S(int n) => LogicalToDeviceUnits(n);

        query.Width = S(300);
        query.Anchor = AnchorStyles.Left;
        format.Items.AddRange(["Any format", "MP3", "MP3 256 kbps or better", "Lossless"]);
        format.SelectedIndex = 0;
        format.Width = S(170);
        format.Anchor = AnchorStyles.Left;
        searchButton = Ui.Button("Search", () => { if (searching != null) searching.Cancel(); else _ = Search(); });
        var top = Ui.Row(query, searchButton, format, freeOnly);
        top.Dock = DockStyle.Top;
        top.Padding = new(4);
        query.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _ = Search(); } };
        format.SelectedIndexChanged += (_, _) => Rebuild();
        freeOnly.CheckedChanged += (_, _) => Rebuild();

        void Col(ListView l, string t, int w, bool right = false) => l.Columns.Add(t, S(w), right ? HorizontalAlignment.Right : HorizontalAlignment.Left);
        Col(folders, "Folder", 330); Col(folders, "Matches", 60, true); Col(folders, "Quality", 110); Col(folders, "Size", 75, true);
        Col(folders, "User", 130); Col(folders, "Availability", 100); Col(folders, "Speed", 80, true);
        Col(files, "File", 420); Col(files, "Time", 60, true); Col(files, "Quality", 110); Col(files, "Size", 75, true);

        folders.RetrieveVirtualItem += (_, e) => e.Item = Row(shown[e.ItemIndex]);
        folders.SelectedIndexChanged += (_, _) => ShowFiles();
        folders.VirtualItemsSelectionRangeChanged += (_, _) => ShowFiles();
        folders.ItemActivate += (_, _) => _ = DownloadFolders();
        folders.ColumnClick += (_, e) =>
        {
            descending = e.Column == sortColumn ? !descending : e.Column is 1 or 2 or 3 or 6;
            sortColumn = e.Column;
            Native.ShowSortArrow(folders, sortColumn, descending);
            Rebuild();
        };
        files.ItemActivate += (_, _) => DownloadFiles();

        var bottom = Ui.Row(Ui.Button("Download Album", () => _ = DownloadFolders()), Ui.Button("Download Selected Songs", DownloadFiles), status);
        bottom.Dock = DockStyle.Bottom;
        bottom.Padding = new(4);
        split.Panel1.Controls.Add(folders);
        split.Panel2.Controls.Add(files);
        Controls.Add(split);
        Controls.Add(top);
        Controls.Add(bottom);
        refresh.Tick += (_, _) => TakeResults();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (splitSet || Height < 300) return;
        splitSet = true;
        split.SplitterDistance = split.Height * 6 / 10;
    }

    public void FocusSearch() => query.Focus();

    static string Quality(IReadOnlyList<RemoteFile> f)
    {
        var types = f.Select(x => x.Extension.TrimStart('.').ToUpperInvariant()).Distinct().Take(3).ToList();
        var rates = f.Where(x => x.Bitrate > 0 && !x.Lossless).Select(x => x.Bitrate!.Value).ToList();
        return string.Join("/", types) + (rates.Count > 0 ? $" {(int)rates.Average()}" : "");
    }

    static ListViewItem Row(RemoteFolder f) => new([
        f.Name, f.Files.Count.ToString(), Quality(f.Files), Ui.Size(f.Files.Sum(x => x.Size)), f.User,
        f.FreeSlot ? "Now" : f.Queue > 0 ? $"{f.Queue:N0} waiting" : "Busy",
        f.Speed > 0 ? Ui.Size(f.Speed) + "/s" : "",
    ]);

    async Task Search()
    {
        var text = query.Text.Trim();
        if (text.Length == 0) return;
        if (!app.Soulseek.IsConnected)
        {
            status.Text = "Connecting to Soulseek…";
            await SignIn();
            if (IsDisposed) return;
            status.Text = "";
            if (!app.Soulseek.IsConnected) return;
        }
        searching?.Cancel();
        var cts = searching = new CancellationTokenSource();
        incoming.Clear();
        all.Clear();
        Rebuild();
        searchButton.Text = "Stop";
        status.Text = "Searching…";
        refresh.Start();
        string? problem = null;
        try
        {
            await app.Soulseek.SearchAsync(text, f => { if (!cts.IsCancellationRequested) incoming.Enqueue(f); }, cts.Token);
        }
        catch (Exception e) when (cts.IsCancellationRequested && e is OperationCanceledException) { }
        catch (Exception e) { Log.Write("Search", e); problem = "Search failed: " + e.Message; }
        if (searching != cts || IsDisposed) return; // a newer search took over
        searching = null;
        refresh.Stop();
        TakeResults();
        searchButton.Text = "Search";
        status.Text = problem ?? (all.Count == 0 ? "Nothing found. Try fewer or different words." : ResultText());
    }

    string ResultText() => Ui.Count(shown.Count, "folder") + (shown.Count < all.Count ? $" of {all.Count:N0}" : "");

    void TakeResults()
    {
        var any = false;
        while (incoming.TryDequeue(out var f)) { all.Add(f); any = true; }
        if (any) Rebuild();
    }

    void Rebuild()
    {
        var selected = SelectedFolders().ToHashSet();
        IEnumerable<RemoteFolder> q = all;
        if (freeOnly.Checked) q = q.Where(f => f.FreeSlot);
        Func<RemoteFile, bool>? want = format.SelectedIndex switch
        {
            1 => f => f.Extension == ".mp3",
            2 => f => f.Extension == ".mp3" && f.Bitrate >= 256,
            3 => f => f.Lossless,
            _ => null,
        };
        if (want != null) q = q.Where(f => f.Files.Any(want));
        IOrderedEnumerable<RemoteFolder> By<K>(Func<RemoteFolder, K> k) => descending ? q.OrderByDescending(k) : q.OrderBy(k);
        shown = (sortColumn switch
        {
            0 => By(f => f.Name),
            1 => By(f => f.Files.Count),
            2 => By(f => f.Files.Any(x => x.Lossless) ? 9999 : f.Files.Average(x => x.Bitrate ?? 0)),
            3 => By(f => f.Files.Sum(x => x.Size)),
            4 => By(f => f.User),
            5 => By(f => f.FreeSlot ? -1 : f.Queue),
            6 => By(f => f.Speed),
            // The most useful first: ready now, then quick.
            _ => q.OrderByDescending(f => f.FreeSlot).ThenBy(f => f.Queue).ThenByDescending(f => f.Speed),
        }).ToList();
        folders.BeginUpdate();
        folders.SelectedIndices.Clear();
        folders.VirtualListSize = shown.Count;
        if (selected.Count > 0)
            for (var i = 0; i < shown.Count; i++) if (selected.Contains(shown[i])) folders.SelectedIndices.Add(i);
        folders.EndUpdate();
        folders.Invalidate();
        ShowFiles();
        if (searching != null) status.Text = $"Searching… {ResultText()}";
        else if (all.Count > 0) status.Text = ResultText();
    }

    List<RemoteFolder> SelectedFolders() => folders.SelectedIndices.Cast<int>().Where(i => i < shown.Count).Select(i => shown[i]).ToList();

    List<RemoteFile> listed = [];

    void ShowFiles()
    {
        var list = SelectedFolders().SelectMany(f => f.Files).ToList();
        if (list.SequenceEqual(listed)) return;
        listed = list;
        files.BeginUpdate();
        files.Items.Clear();
        files.Items.AddRange(list.Select(f => new ListViewItem([
            f.Name, f.Seconds > 0 ? Ui.Time(f.Seconds.Value) : "", Quality([f]), Ui.Size(f.Size),
        ]) { Tag = f }).ToArray());
        files.EndUpdate();
    }

    async Task DownloadFolders()
    {
        var chosen = SelectedFolders();
        if (chosen.Count == 0) { status.Text = "Select an album first."; return; }
        foreach (var f in chosen)
        {
            status.Text = $"Getting the song list for {f.Name}…";
            IReadOnlyList<RemoteFile> songs = f.Files;
            var complete = true;
            try
            {
                var full = await app.Soulseek.GetFolderAsync(f);
                if (full.Count > 0) songs = full;
            }
            catch (Exception e) { Log.Write("Listing a folder", e); complete = false; }
            if (IsDisposed) return;
            app.Soulseek.Enqueue(songs);
            status.Text = $"Downloading {Ui.Count(songs.Count, "song")} from {f.Name}."
                + (complete ? "" : " The user's full list was not available, so only the matching songs were added.");
        }
    }

    void DownloadFiles()
    {
        var chosen = files.SelectedItems.Cast<ListViewItem>().Select(i => (RemoteFile)i.Tag!).ToList();
        if (chosen.Count == 0) { status.Text = "Select the songs you want below."; return; }
        app.Soulseek.Enqueue(chosen);
        status.Text = $"Downloading {Ui.Count(chosen.Count, "song")}.";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { searching?.Cancel(); refresh.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>Current and finished downloads.</summary>
sealed class DownloadsView : UserControl
{
    readonly AppState app;
    readonly SmoothListView list = new() { MultiSelect = true };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 700 };

    public DownloadsView(AppState app)
    {
        this.app = app;
        Dock = DockStyle.Fill;
        BackColor = SystemColors.Window;
        foreach (var (name, width) in new[] { ("File", 300), ("Album Folder", 200), ("Status", 260), ("Size", 80), ("User", 130) })
            list.Columns.Add(name, LogicalToDeviceUnits(width));
        var bottom = Ui.Row(
            Ui.Button("Cancel Selected", () => { foreach (var d in Selected()) app.Soulseek.CancelDownload(d); }),
            Ui.Button("Try Again", () => { foreach (var d in Selected()) if (d.State != DownloadState.Finished) app.Soulseek.Retry(d); }),
            Ui.Button("Clear Finished", app.Soulseek.ClearFinished));
        bottom.Dock = DockStyle.Bottom;
        bottom.Padding = new(4);
        Controls.Add(list);
        Controls.Add(bottom);
        timer.Tick += (_, _) => RefreshRows();
        list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) foreach (var d in Selected()) app.Soulseek.CancelDownload(d); };
    }

    List<Download> Selected() => list.SelectedItems.Cast<ListViewItem>().Select(i => (Download)i.Tag!).ToList();

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        timer.Enabled = Visible;
        if (Visible) RefreshRows();
    }

    string StatusText(Download d) => d.State switch
    {
        DownloadState.Queued => app.Soulseek.IsConnected ? "Starting" : "Waiting for connection",
        DownloadState.Waiting => "Waiting for the user",
        DownloadState.Downloading => $"{(d.Size > 0 ? 100 * d.Received / d.Size : 0)}% at {Ui.Size((long)d.Speed)}/s",
        DownloadState.Finished => d.Error ?? "In your library",
        DownloadState.Cancelled => "Cancelled",
        _ => d.Error ?? "Failed",
    };

    void RefreshRows()
    {
        var now = app.Soulseek.Downloads;
        if (now.Count != list.Items.Count || !now.SequenceEqual(list.Items.Cast<ListViewItem>().Select(i => (Download)i.Tag!)))
        {
            var selected = Selected().ToHashSet();
            list.BeginUpdate();
            list.Items.Clear();
            list.Items.AddRange(now.Select(d => new ListViewItem([d.FileName, d.FolderName, StatusText(d), Ui.Size(d.Size), d.User]) { Tag = d, Selected = selected.Contains(d) }).ToArray());
            list.EndUpdate();
            return;
        }
        foreach (ListViewItem i in list.Items)
        {
            var text = StatusText((Download)i.Tag!);
            if (i.SubItems[2].Text != text) i.SubItems[2].Text = text;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }
}
