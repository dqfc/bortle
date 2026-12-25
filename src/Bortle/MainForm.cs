using System.Diagnostics;
using Bortle.Core;
using Timer = System.Windows.Forms.Timer;

namespace Bortle;

sealed class MainForm : Form, ISongActions
{
    readonly AppState app;
    readonly TreeView sidebar = new() { Dock = DockStyle.Fill, HideSelection = false, FullRowSelect = true, ShowLines = false, ShowRootLines = false, ShowPlusMinus = false, BorderStyle = BorderStyle.None, AllowDrop = true, LabelEdit = true, BackColor = Color.FromArgb(238, 241, 246) };
    readonly Panel content = new() { Dock = DockStyle.Fill, BackColor = SystemColors.Window };
    readonly SplitContainer split = new() { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
    readonly NowPlayingDisplay display = new();
    readonly GlyphButton playButton = new(Glyph.Play);
    readonly TextBox searchBox = new() { PlaceholderText = "Search library" };
    readonly SongList songs;
    readonly AlbumView albums;
    readonly SoulseekView soulseek;
    readonly DownloadsView downloads;
    readonly Panel musicPage = new() { Dock = DockStyle.Fill };
    readonly TableLayoutPanel browser = new() { Dock = DockStyle.Top, ColumnCount = 3, RowCount = 1, Visible = false };
    readonly ListBox[] browse;
    readonly ToolStripStatusLabel summary = new() { Spring = true };
    readonly ToolStripStatusLabel network = new() { IsLink = true, LinkBehavior = LinkBehavior.HoverUnderline };
    readonly ToolStripButton shuffleButton = new("Shuffle") { CheckOnClick = true };
    readonly ToolStripButton repeatButton = new();
    readonly ToolStripProgressBar jobBar = new() { Visible = false };
    readonly ToolStripStatusLabel jobText = new() { Visible = false };
    readonly ToolStripButton jobCancel = new("Cancel") { Visible = false };
    readonly ToolStripMenuItem showBrowser = new("Column &Browser") { CheckOnClick = true, ShortcutKeys = Keys.Control | Keys.B };
    readonly Timer clock = new() { Interval = 250 };
    readonly Timer refreshLater = new() { Interval = 250 };
    readonly Timer rescanLater = new() { Interval = 1200 };
    readonly TreeNode musicNode = new("Music"), albumsNode = new("Albums"), recentNode = new("Recently Added");
    readonly TreeNode searchNode = new("Search"), downloadsNode = new("Downloads");
    readonly TreeNode playersNode = new("PLAYERS"), playlistsNode = new("PLAYLISTS");

    List<PlayerDevice> players = [];
    PlayerView? playerView;
    CancellationTokenSource? job;
    bool scanning, rescan, updatingBrowser, reallyClose;
    Track? playing;

    public MainForm(AppState app)
    {
        this.app = app;
        Text = "Bortle";
        Font = SystemFonts.MessageBoxFont!;
        using (var s = typeof(MainForm).Assembly.GetManifestResourceStream("Bortle.ico")) if (s != null) Icon = new Icon(s);
        AllowDrop = true;
        KeyPreview = true;
        int S(int n) => LogicalToDeviceUnits(n);
        ClientSize = new Size(S(1120), S(700));
        MinimumSize = new Size(S(760), S(480));
        StartPosition = FormStartPosition.CenterScreen;

        songs = new SongList(this);
        albums = new AlbumView(this);
        soulseek = new SoulseekView(app) { SignIn = SignIn };
        downloads = new DownloadsView(app);

        browse = [new ListBox(), new ListBox(), new ListBox()];
        browser.Height = S(150);
        browser.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (var i = 0; i < 3; i++)
        {
            var level = i;
            browser.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
            browse[i].Dock = DockStyle.Fill;
            browse[i].IntegralHeight = false;
            browse[i].Margin = new(0, 0, 1, 1);
            browse[i].SelectedIndexChanged += (_, _) => { if (!updatingBrowser) { UpdateBrowser(level + 1); ShowSongs(); } };
            browser.Controls.Add(browse[i], i, 0);
        }
        musicPage.Controls.Add(songs);
        musicPage.Controls.Add(browser);

        split.Panel1.Controls.Add(sidebar);
        split.Panel2.Controls.Add(content);
        Controls.Add(split);
        Controls.Add(BuildToolbar());
        Controls.Add(BuildStatusBar());
        Controls.Add(BuildMenu());
        split.Panel1MinSize = S(120);
        split.SplitterDistance = S(190);

        BuildSidebar();
        songs.SortBy(4, false);

        app.Library.Changed += () => OnUi(() => { refreshLater.Stop(); refreshLater.Start(); });
        app.Soulseek.StatusChanged += () => OnUi(UpdateNetwork);
        app.Soulseek.DownloadsChanged += () => OnUi(UpdateDownloadsLabel);
        refreshLater.Tick += (_, _) => { refreshLater.Stop(); RefreshAll(); };
        rescanLater.Tick += (_, _) => { rescanLater.Stop(); _ = ScanPlayers(); };
        clock.Tick += (_, _) => UpdateDisplay();
        app.Audio.Ended += SongEnded;
        app.Audio.Failed += PlaybackFailed;

        sidebar.SelectedNode = musicNode;
        RefreshAll();
        UpdateNetwork();
        UpdateDownloadsLabel();
    }

    void OnUi(Action a)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(a); } catch (InvalidOperationException) { /* closing */ }
    }

    // ---- Layout ----

    Panel BuildToolbar()
    {
        int S(int n) => LogicalToDeviceUnits(n);
        var bar = new Panel { Dock = DockStyle.Top, Height = S(66), BackColor = Color.FromArgb(214, 217, 222) };
        var previous = new GlyphButton(Glyph.Previous) { Bounds = new(S(10), S(17), S(32), S(32)) };
        playButton.Bounds = new(S(46), S(12), S(42), S(42));
        var next = new GlyphButton(Glyph.Next) { Bounds = new(S(92), S(17), S(32), S(32)) };
        previous.Click += (_, _) => Previous();
        playButton.Click += (_, _) => PlayPause();
        next.Click += (_, _) => Next();
        var volume = new TrackBar { Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, Value = (int)(Math.Clamp(app.Settings.Volume, 0, 1) * 100), AutoSize = false, Bounds = new(S(132), S(21), S(110), S(26)), AccessibleName = "Volume" };
        volume.ValueChanged += (_, _) => app.Audio.Volume = app.Settings.Volume = volume.Value / 100f;
        new ToolTip().SetToolTip(volume, "Volume");
        searchBox.TextChanged += (_, _) => { refreshLater.Stop(); refreshLater.Start(); };
        searchBox.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) { searchBox.Clear(); e.SuppressKeyPress = true; } };
        display.Seek += s => app.Audio.Position = TimeSpan.FromSeconds(s);
        bar.Controls.AddRange([previous, playButton, next, volume, display, searchBox]);
        bar.Layout += (_, _) =>
        {
            searchBox.Bounds = new(bar.Width - S(190), (bar.Height - searchBox.Height) / 2, S(176), searchBox.Height);
            display.Bounds = new(S(254), S(6), Math.Max(S(100), searchBox.Left - S(268)), bar.Height - S(12));
        };
        return bar;
    }

    StatusStrip BuildStatusBar()
    {
        var s = new StatusStrip { ShowItemToolTips = true };
        shuffleButton.Checked = app.Settings.Shuffle;
        shuffleButton.CheckedChanged += (_, _) => app.Queue.SetShuffle(app.Settings.Shuffle = shuffleButton.Checked);
        repeatButton.Click += (_, _) => { app.Settings.Repeat = (RepeatMode)(((int)app.Settings.Repeat + 1) % 3); UpdateRepeat(); };
        UpdateRepeat();
        jobCancel.Click += (_, _) => { job?.Cancel(); jobCancel.Enabled = false; };
        network.Click += (_, _) => { if (app.Soulseek.IsConnected) Select(searchNode); else _ = SignIn(); };
        s.Items.AddRange([shuffleButton, repeatButton, summary, jobText, jobBar, jobCancel, network]);
        return s;
    }

    void UpdateRepeat()
    {
        repeatButton.Text = app.Settings.Repeat switch { RepeatMode.All => "Repeat: All", RepeatMode.One => "Repeat: One", _ => "Repeat: Off" };
        repeatButton.Checked = app.Settings.Repeat != RepeatMode.Off;
    }

    MenuStrip BuildMenu()
    {
        static ToolStripMenuItem Item(string text, Action a, Keys keys = Keys.None)
        {
            var i = new ToolStripMenuItem(text, null, (_, _) => a());
            if (keys != Keys.None) i.ShortcutKeys = keys;
            return i;
        }
        static ToolStripMenuItem Menu(string text, params ToolStripItem[] items)
        {
            var m = new ToolStripMenuItem(text);
            m.DropDownItems.AddRange(items);
            return m;
        }
        showBrowser.CheckedChanged += (_, _) => { Select(musicNode); browser.Visible = showBrowser.Checked; UpdateBrowser(0); ShowSongs(); };
        var menu = new MenuStrip { BackColor = SystemColors.Control };
        menu.Items.AddRange([
            Menu("&File",
                Item("&Add Files to Library…", AddFiles, Keys.Control | Keys.O),
                Item("Add F&older to Library…", AddFolder, Keys.Control | Keys.Shift | Keys.O),
                new ToolStripSeparator(),
                Item("&New Playlist…", () => NewPlaylist([]), Keys.Control | Keys.N),
                Item("Delete &Playlist", DeletePlaylist),
                new ToolStripSeparator(),
                Item("E&xit", Close)),
            Menu("&Edit",
                Item("Get &Info…", () => ShowInfo(songs.Selected), Keys.Control | Keys.I),
                Item("&Find in Library", () => searchBox.Focus(), Keys.Control | Keys.F),
                new ToolStripSeparator(),
                Item("&Preferences…", () => _ = ShowPreferences(false), Keys.Control | Keys.Oemcomma)),
            Menu("&View",
                Item("&Music", () => Select(musicNode), Keys.Control | Keys.D1),
                Item("&Albums", () => Select(albumsNode), Keys.Control | Keys.D2),
                Item("&Recently Added", () => Select(recentNode), Keys.Control | Keys.D3),
                new ToolStripSeparator(),
                showBrowser),
            Menu("&Controls",
                Item("&Play / Pause", PlayPause, Keys.Control | Keys.P),
                Item("&Next Song", Next, Keys.Control | Keys.Right),
                Item("P&revious Song", Previous, Keys.Control | Keys.Left),
                Item("Show &Current Song", ShowPlaying, Keys.Control | Keys.L)),
            Menu("&Players",
                Item("&Look for Players", () => _ = ScanPlayers(), Keys.F5),
                Item("Use a &Folder as a Player…", AddPlayerFolder)),
            Menu("&Soulseek",
                Item("&Search", () => { Select(searchNode); soulseek.FocusSearch(); }, Keys.Control | Keys.K),
                Item("&Downloads", () => Select(downloadsNode)),
                new ToolStripSeparator(),
                Item("&Connect", () => _ = SignIn()),
                Item("D&isconnect", app.Soulseek.Disconnect),
                Item("&Account Settings…", () => _ = ShowPreferences(true))),
            Menu("&Help", Item("&About Bortle", About)),
        ]);
        MainMenuStrip = menu;
        return menu;
    }

    // ---- Sidebar ----

    void BuildSidebar()
    {
        sidebar.ItemHeight = LogicalToDeviceUnits(22);
        sidebar.Indent = LogicalToDeviceUnits(10);
        Native.ExplorerTheme(sidebar);
        var library = new TreeNode("LIBRARY", [musicNode, albumsNode, recentNode]);
        var net = new TreeNode("SOULSEEK", [searchNode, downloadsNode]);
        sidebar.Nodes.AddRange([library, net, playersNode, playlistsNode]);
        foreach (TreeNode n in sidebar.Nodes) n.ForeColor = Color.FromArgb(105, 115, 130);
        sidebar.ExpandAll();
        sidebar.BeforeCollapse += (_, e) => e.Cancel = true;
        sidebar.BeforeSelect += (_, e) => e.Cancel = e.Node?.Parent == null;
        sidebar.AfterSelect += (_, _) => ShowPage();
        sidebar.BeforeLabelEdit += (_, e) => e.CancelEdit = e.Node?.Tag is not Playlist;
        sidebar.AfterLabelEdit += (_, e) =>
        {
            var name = e.Label?.Trim();
            if (e.Node?.Tag is Playlist p && !string.IsNullOrEmpty(name)) app.Library.EditPlaylist(p, x => x.Name = name);
            else e.CancelEdit = true;
        };
        sidebar.NodeMouseDoubleClick += (_, e) =>
        {
            if (e.Node?.Tag is Playlist p && app.Library.TracksOf(p) is { Count: > 0 } t) Play(t, t[0]);
        };
        sidebar.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) DeletePlaylist(); else if (e.KeyCode == Keys.F2) sidebar.SelectedNode?.BeginEdit(); };
        sidebar.ItemDrag += (_, e) =>
        {
            if ((e.Item as TreeNode)?.Tag is Playlist p) DoDragDrop(new DataObject("Bortle.Playlist", p.Id.ToString()), DragDropEffects.Copy);
        };
        sidebar.DragOver += (_, e) => e.Effect = DropAction(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
        sidebar.DragDrop += (_, e) => DropAction(e)?.Invoke();
        sidebar.NodeMouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.Node?.Parent == null) return;
            sidebar.SelectedNode = e.Node;
            var menu = new ContextMenuStrip();
            if (e.Node.Tag is Playlist p)
            {
                var tracks = app.Library.TracksOf(p);
                menu.Items.Add("Play", null, (_, _) => { if (tracks.Count > 0) Play(tracks, tracks[0]); });
                menu.Items.Add("Rename", null, (_, _) => e.Node.BeginEdit());
                foreach (var d in players) menu.Items.Add($"Copy to {d.Name.Replace("&", "&&")}", null, (_, _) => CopyToPlayer(d, tracks));
                menu.Items.Add("Delete Playlist", null, (_, _) => DeletePlaylist());
            }
            else if (e.Node.Tag is PlayerDevice { Eject: not null } d) menu.Items.Add("Eject", null, (_, _) => Eject(d));
            menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
            if (menu.Items.Count > 0) menu.Show(sidebar, e.Location); else menu.Dispose();
        };
    }

    Action? DropAction(DragEventArgs e)
    {
        var node = sidebar.GetNodeAt(sidebar.PointToClient(new Point(e.X, e.Y)));
        IReadOnlyList<Track>? tracks = SongList.Dragged;
        if (tracks == null && e.Data?.GetData("Bortle.Playlist") is string id && app.Library.Playlists.FirstOrDefault(p => p.Id.ToString() == id) is { } list)
            tracks = app.Library.TracksOf(list);
        if (tracks is { Count: > 0 })
            return node switch
            {
                { Tag: Playlist p } => () => AddToPlaylist(p, tracks),
                { Tag: PlayerDevice d } => () => CopyToPlayer(d, tracks),
                _ when node == playlistsNode => () => NewPlaylist(tracks),
                _ => null,
            };
        if (tracks == null && e.Data?.GetData(DataFormats.FileDrop) is string[] files) return () => Import(files);
        return null;
    }

    void Select(TreeNode node) => sidebar.SelectedNode = node;

    static void SyncNodes<T>(TreeNode parent, IReadOnlyList<T> items, Func<T, string> text) where T : class
    {
        var same = parent.Nodes.Count == items.Count && items.Select((x, i) => ReferenceEquals(parent.Nodes[i].Tag, x)).All(b => b);
        if (!same)
        {
            parent.Nodes.Clear();
            parent.Nodes.AddRange(items.Select(x => new TreeNode(text(x)) { Tag = x }).ToArray());
            parent.Expand();
        }
        else for (var i = 0; i < items.Count; i++) if (parent.Nodes[i].Text != text(items[i])) parent.Nodes[i].Text = text(items[i]);
    }

    void UpdatePlaylistNodes()
    {
        var chosen = sidebar.SelectedNode?.Tag as Playlist;
        SyncNodes(playlistsNode, app.Library.Playlists, p => p.Name);
        if (chosen != null && sidebar.SelectedNode?.Tag != chosen)
            Select(playlistsNode.Nodes.Cast<TreeNode>().FirstOrDefault(n => n.Tag == chosen) ?? musicNode);
    }

    void ShowPage()
    {
        var node = sidebar.SelectedNode;
        Control page;
        if (node?.Tag is PlayerDevice d)
        {
            var old = playerView;
            page = playerView = new PlayerView(app, d) { RunJob = RunJob, EjectPlayer = () => Eject(d), ForgetPlayer = () => ForgetFolder(d) };
            SwapPage(page);
            old?.Dispose();
        }
        else
        {
            page = node == albumsNode ? albums : node == searchNode ? soulseek : node == downloadsNode ? downloads : musicPage;
            SwapPage(page);
            playerView?.Dispose();
            playerView = null;
        }
        browser.Visible = node == musicNode && showBrowser.Checked;
        searchBox.Enabled = page == albums || page == musicPage;
        songs.Playlist = node?.Tag as Playlist;
        // Playlists and new music keep their own order; the library sorts by artist.
        if (page == musicPage) songs.SortBy(node == musicNode ? 4 : -1, false);
        ShowSongs();
    }

    void SwapPage(Control page)
    {
        if (content.Controls.Count == 1 && content.Controls[0] == page) return;
        content.SuspendLayout();
        content.Controls.Clear();
        page.Dock = DockStyle.Fill;
        content.Controls.Add(page);
        content.ResumeLayout();
    }

    void RefreshAll()
    {
        UpdatePlaylistNodes();
        UpdateBrowser(0);
        ShowSongs();
    }

    // ---- Songs on show ----

    bool Matches(Track t, string[] words) => words.All(w =>
        Has(t.Title, w) || Has(t.Artist, w) || Has(t.Album, w) || Has(t.AlbumArtist, w) || Has(t.Genre, w));

    static readonly System.Globalization.CompareInfo Compare = System.Globalization.CultureInfo.CurrentCulture.CompareInfo;
    // Ignores accents, so "bjork" finds "Björk".
    static bool Has(string text, string word) =>
        Compare.IndexOf(text, word, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0;

    void ShowSongs()
    {
        var node = sidebar.SelectedNode;
        var words = searchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (node == albumsNode)
        {
            var list = app.Library.Albums().Where(a => words.Length == 0 || words.All(w => Has(a.Title, w) || Has(a.Artist, w) || a.Tracks.Any(t => Has(t.Title, w)))).ToList();
            albums.SetAlbums(list);
            summary.Text = Ui.Count(list.Count, "album");
            return;
        }
        if (node == searchNode || node == downloadsNode || node?.Tag is PlayerDevice) { summary.Text = ""; return; }

        IEnumerable<Track> q = node?.Tag is Playlist p ? app.Library.TracksOf(p)
            : node == recentNode ? app.Library.Tracks.Where(t => t.DateAdded > DateTime.UtcNow.AddDays(-90)).OrderByDescending(t => t.DateAdded)
            : app.Library.Tracks;
        if (node == musicNode && showBrowser.Checked) q = q.Where(t => InBrowser(t, 3));
        if (words.Length > 0) q = q.Where(t => Matches(t, words));
        songs.SetTracks(q);
        var shown = songs.Shown;
        var time = TimeSpan.FromSeconds(shown.Sum(t => t.Seconds));
        summary.Text = shown.Count == 0
            ? (app.Library.Tracks.Count == 0 ? "Your library is empty. Drop music files or folders here to add them." : "No songs")
            : $"{Ui.Count(shown.Count, "song")}, {(time.TotalDays >= 1 ? $"{time.TotalDays:0.0} days" : time.TotalHours >= 1 ? $"{time.TotalHours:0.0} hours" : $"{time.TotalMinutes:0} minutes")}, {Ui.Size(shown.Sum(t => t.Size))}";
    }

    static string BrowseKey(Track t, int level) => level switch
    {
        0 => t.Genre.Length > 0 ? t.Genre : "No Genre",
        1 => Library.GroupingArtist(t),
        _ => t.DisplayAlbum,
    };

    bool InBrowser(Track t, int levels)
    {
        for (var i = 0; i < levels; i++)
            if (browse[i].SelectedIndex > 0 && !string.Equals(BrowseKey(t, i), (string)browse[i].SelectedItem!, StringComparison.CurrentCultureIgnoreCase)) return false;
        return true;
    }

    void UpdateBrowser(int from)
    {
        if (!showBrowser.Checked) return;
        updatingBrowser = true;
        for (var i = from; i < 3; i++)
        {
            var chosen = browse[i].SelectedIndex > 0 ? (string)browse[i].SelectedItem! : null;
            var names = app.Library.Tracks.Where(t => InBrowser(t, i)).Select(t => BrowseKey(t, i))
                .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
            browse[i].BeginUpdate();
            browse[i].Items.Clear();
            browse[i].Items.Add($"All ({Ui.Count(names.Length, new[] { "Genre", "Artist", "Album" }[i])})");
            browse[i].Items.AddRange(names);
            browse[i].SelectedIndex = chosen == null ? 0 : Math.Max(0, browse[i].FindStringExact(chosen));
            browse[i].EndUpdate();
        }
        updatingBrowser = false;
    }

    // ---- Playback ----

    public Track? Playing => playing;

    public void Play(IReadOnlyList<Track> list, Track first)
    {
        app.Queue.Start(list, first);
        PlayCurrent();
    }

    void PlayCurrent()
    {
        playing = app.Queue.Current;
        if (playing == null) app.Audio.Stop();
        else if (!File.Exists(playing.Path)) { PlaybackFailed("The file is missing:\n" + playing.Path); return; }
        else app.Audio.Play(playing.Path);
        if (!app.Audio.IsLoaded) playing = null;
        clock.Enabled = app.Audio.IsLoaded;
        songs.Invalidate();
        UpdateDisplay();
    }

    void SongEnded()
    {
        if (playing is { } t)
        {
            t.PlayCount++;
            t.LastPlayed = DateTime.UtcNow;
            app.Library.NotifyChanged();
        }
        if (app.Queue.Next(app.Settings.Repeat, automatic: true) == null) { playing = null; app.Audio.Stop(); clock.Stop(); songs.Invalidate(); UpdateDisplay(); }
        else PlayCurrent();
    }

    void PlaybackFailed(string message)
    {
        app.Audio.Stop();
        var t = app.Queue.Current;
        Log.Write("Playback", new Exception($"{t?.Path}: {message}"));
        playing = null;
        songs.Invalidate();
        UpdateDisplay();
        Ui.Error(this, $"\"{t?.Title}\" can't be played.\n\n{message}");
    }

    void PlayPause()
    {
        if (app.Audio.IsPlaying) app.Audio.Pause();
        else if (app.Audio.IsLoaded) app.Audio.Resume();
        else if (songs.Shown.Count > 0) Play(songs.Shown, songs.Selected.FirstOrDefault() ?? songs.Shown[app.Settings.Shuffle ? Random.Shared.Next(songs.Shown.Count) : 0]);
        UpdateDisplay();
    }

    void Next()
    {
        if (app.Queue.Next(app.Settings.Repeat, automatic: false) != null) PlayCurrent();
    }

    void Previous()
    {
        // Like a CD player: restart the song first, then step back.
        if (app.Audio.Position.TotalSeconds > 3) { app.Audio.Position = TimeSpan.Zero; UpdateDisplay(); return; }
        if (app.Queue.Previous() != null) PlayCurrent();
    }

    void UpdateDisplay()
    {
        playButton.Glyph = app.Audio.IsPlaying ? Glyph.Pause : Glyph.Play;
        if (playing is { } t)
        {
            display.Show(t.Title, t.Album.Length > 0 ? $"{t.DisplayArtist} — {t.Album}" : t.DisplayArtist, app.Audio.Position.TotalSeconds, app.Audio.Length.TotalSeconds);
            if (Text != $"{t.Title} – Bortle") Text = $"{t.Title} – Bortle";
        }
        else { display.Show("", "", 0, 0); if (Text != "Bortle") Text = "Bortle"; }
    }

    void ShowPlaying()
    {
        if (playing is not { } t) return;
        searchBox.Clear();
        Select(musicNode);
        ShowSongs();
        var i = songs.Shown.ToList().IndexOf(t);
        if (i < 0) return;
        songs.SelectedIndices.Clear();
        songs.SelectedIndices.Add(i);
        songs.EnsureVisible(i);
        songs.Focus();
    }

    // ---- ISongActions ----

    public IReadOnlyList<PlayerDevice> Players => players;
    public Library Library => app.Library;

    public void PlayNext(IReadOnlyList<Track> tracks)
    {
        if (app.Queue.Current == null || !app.Audio.IsLoaded) Play(tracks, tracks[0]);
        else app.Queue.PlayNext(tracks);
    }

    public void ShowInfo(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return;
        using var d = new InfoDialog(tracks);
        if (d.ShowDialog(this) != DialogResult.OK) return;
        // Windows cannot change a file while it is playing, so let go of it for a moment.
        var current = playing != null && tracks.Contains(playing) ? playing : null;
        var (at, was) = (app.Audio.Position, app.Audio.IsPlaying);
        if (current != null) app.Audio.Stop();
        UseWaitCursor = true;
        List<string> errors;
        try { errors = d.Apply(app.Library); }
        finally { UseWaitCursor = false; }
        if (current != null) app.Audio.Play(current.Path, at, paused: !was);
        if (d.ArtworkChanged) albums.ForgetCovers();
        app.Library.NotifyChanged();
        ShowErrors("Some songs could not be changed.", errors);
    }

    public void Rate(IReadOnlyList<Track> tracks, int stars)
    {
        foreach (var t in tracks) t.Rating = stars;
        app.Library.NotifyChanged();
    }

    public void ShowInExplorer(Track t)
    {
        if (File.Exists(t.Path)) Process.Start("explorer.exe", $"/select,\"{t.Path}\"").Dispose();
        else Ui.Error(this, "The file is missing:\n" + t.Path);
    }

    public void AddToPlaylist(Playlist p, IReadOnlyList<Track> tracks) => app.Library.EditPlaylist(p, x => x.TrackIds.AddRange(tracks.Select(t => t.Id)));
    public void AddToNewPlaylist(IReadOnlyList<Track> tracks) => NewPlaylist(tracks);

    public void Delete(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return;
        var what = tracks.Count == 1 ? $"\"{tracks[0].Title}\"" : Ui.Count(tracks.Count, "song");
        var recycle = new TaskDialogButton("Move to Recycle Bin");
        var keep = new TaskDialogButton("Keep Files");
        var page = new TaskDialogPage
        {
            Caption = "Bortle",
            Heading = $"Delete {what} from your library?",
            Text = $"You can also move the {(tracks.Count == 1 ? "file" : "files")} to the Recycle Bin.",
            Icon = TaskDialogIcon.Warning,
            Buttons = { recycle, keep, TaskDialogButton.Cancel },
            DefaultButton = TaskDialogButton.Cancel,
        };
        var answer = TaskDialog.ShowDialog(this, page);
        if (answer != recycle && answer != keep) return;
        if (playing != null && tracks.Contains(playing)) { app.Audio.Stop(); playing = null; UpdateDisplay(); }
        app.Queue.Remove(tracks);
        var errors = new List<string>();
        if (answer == recycle)
            foreach (var t in tracks.Where(t => File.Exists(t.Path)))
                try { Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(t.Path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { errors.Add($"{t.Title}: {e.Message}"); }
        app.Library.Remove(tracks);
        ShowErrors("Some files could not be deleted.", errors);
    }

    public void CopyToPlayer(PlayerDevice player, IReadOnlyList<Track> tracks)
    {
        if (tracks.Count > 0) RunJob($"Copying to {player.Name}", (progress, ct) => PlayerJobs.Sync(app, player, tracks, false, progress, ct));
    }

    // ---- Playlists ----

    void NewPlaylist(IReadOnlyList<Track> tracks)
    {
        var suggested = tracks.Count > 0 && tracks.All(t => t.Album == tracks[0].Album) ? tracks[0].Album : "";
        if (Ui.Ask(this, "New Playlist", "Playlist name", suggested) is not { } name) return;
        var p = app.Library.CreatePlaylist(name, tracks);
        UpdatePlaylistNodes();
        if (tracks.Count == 0) Select(playlistsNode.Nodes.Cast<TreeNode>().First(n => n.Tag == p));
    }

    void DeletePlaylist()
    {
        if (sidebar.SelectedNode?.Tag is Playlist p && Ui.Confirm(this, $"Delete the playlist \"{p.Name}\"?\n\nIts songs stay in your library.")) app.Library.DeletePlaylist(p);
    }

    // ---- Adding music ----

    void AddFiles()
    {
        using var d = new OpenFileDialog { Multiselect = true, Title = "Add to Library", Filter = "Music|" + string.Join(';', AudioFiles.Extensions.Select(e => "*" + e)) };
        if (d.ShowDialog(this) == DialogResult.OK) Import(d.FileNames);
    }

    void AddFolder()
    {
        using var d = new FolderBrowserDialog { Description = "Choose a folder of music to add", UseDescriptionForTitle = true };
        if (d.ShowDialog(this) == DialogResult.OK) Import([d.SelectedPath]);
    }

    void Import(string[] paths) => RunJob("Adding music", (progress, ct) =>
    {
        var result = new SyncResult();
        progress.Report(new(0, 0, "Looking for music"));
        var files = paths.SelectMany(p => Directory.Exists(p) ? AudioFiles.Find(p) : AudioFiles.IsAudio(p) ? [p] : []).ToList();
        try
        {
            for (var i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress.Report(new(i, files.Count, Path.GetFileName(files[i])));
                try { app.Library.Import(files[i]); result.Copied++; }
                catch (Exception e) when (e is not OperationCanceledException) { result.Errors.Add($"{Path.GetFileName(files[i])}: {e.Message}"); }
                if (i % 50 == 49) app.Library.NotifyChanged();
            }
        }
        finally { app.Library.NotifyChanged(); }
        if (files.Count == 0) result.Errors.Add("No music files were found there.");
        return result;
    });

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        if (SongList.Dragged == null && e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy;
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        if (SongList.Dragged == null && e.Data?.GetData(DataFormats.FileDrop) is string[] files) Import(files);
    }

    // ---- Background jobs ----

    async void RunJob(string title, Func<IProgress<SyncProgress>, CancellationToken, SyncResult?> work)
    {
        if (job != null) { Ui.Error(this, "Bortle is still busy. Wait for the current task to finish, or cancel it."); return; }
        var cts = job = new CancellationTokenSource();
        jobText.Text = title;
        jobText.Visible = jobBar.Visible = jobCancel.Visible = jobCancel.Enabled = true;
        jobBar.Value = 0;
        long last = 0;
        var progress = new Progress<SyncProgress>(p =>
        {
            // A fast import reports thousands of times; the eye needs only a few per second.
            if (job != cts || Environment.TickCount64 - last < 60 && p.Done < p.Total) return;
            last = Environment.TickCount64;
            jobBar.Value = p.Total > 0 ? Math.Min(100, 100 * p.Done / p.Total) : 0;
            var name = p.Text.Length > 45 ? p.Text[..44] + "…" : p.Text;
            jobText.Text = p.Total > 0 ? $"{title}: {Math.Min(p.Done + 1, p.Total)} of {p.Total} – {name}" : $"{title}: {name}";
        });
        SyncResult? result = null;
        string? failure = null;
        try { result = await Task.Run(() => work(progress, cts.Token)); }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Write(title, e); failure = e.Message; }
        job = null;
        cts.Dispose();
        if (IsDisposed) return;
        jobText.Visible = jobBar.Visible = jobCancel.Visible = false;
        if (reallyClose) { Close(); return; }
        if (playerView != null) _ = playerView.LoadContents();
        if (failure != null) Ui.Error(this, $"{title} did not finish.\n\n{failure}");
        else if (result?.Errors.Count > 0) ShowErrors($"{title} finished, but there were problems.", result.Errors);
    }

    void ShowErrors(string heading, List<string> errors)
    {
        if (errors.Count == 0) return;
        foreach (var e in errors) Log.Write(heading, new Exception(e));
        Ui.Error(this, heading + "\n\n" + string.Join("\n", errors.Take(8)) + (errors.Count > 8 ? $"\n…and {errors.Count - 8} more" : ""));
    }

    // ---- Players ----

    async Task ScanPlayers()
    {
        if (scanning) { rescan = true; return; }
        scanning = true;
        do
        {
            rescan = false;
            var extra = app.Settings.ExtraPlayerFolders.ToList();
            var found = await Task.Run(() => PlayerDetector.Scan(extra));
            if (IsDisposed) return;
            // Keep known players as they are, so their page does not reset.
            var selected = (sidebar.SelectedNode?.Tag as PlayerDevice)?.Id;
            var keep = players.ToDictionary(p => p.Id);
            players = found.DistinctBy(p => p.Id).Select(p => keep.TryGetValue(p.Id, out var old) && old.Name == p.Name ? old : p).ToList();
            var chosen = players.FirstOrDefault(p => p.Id == selected);
            var before = sidebar.SelectedNode;
            SyncNodes(playersNode, players, p => p.Name);
            if (selected != null && (sidebar.SelectedNode != before || before?.TreeView == null))
                Select(chosen != null ? playersNode.Nodes.Cast<TreeNode>().First(n => n.Tag == chosen) : musicNode);
        } while (rescan);
        scanning = false;
    }

    void AddPlayerFolder()
    {
        using var d = new FolderBrowserDialog { Description = "Choose the player's drive, memory card or folder", UseDescriptionForTitle = true };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        if (Library.IsInside(app.Settings.MusicFolder, d.SelectedPath) || Library.IsInside(d.SelectedPath, app.Settings.MusicFolder)
            || string.Equals(d.SelectedPath, app.Settings.MusicFolder, StringComparison.OrdinalIgnoreCase))
        {
            Ui.Error(this, "That folder overlaps your music library. Choose a different one.");
            return;
        }
        if (!app.Settings.ExtraPlayerFolders.Contains(d.SelectedPath, StringComparer.OrdinalIgnoreCase)) app.Settings.ExtraPlayerFolders.Add(d.SelectedPath);
        app.SaveSettings();
        _ = ScanPlayers();
    }

    void ForgetFolder(PlayerDevice d)
    {
        app.Settings.ExtraPlayerFolders.RemoveAll(f => d.Id == "folder:" + f.ToUpperInvariant());
        app.SaveSettings();
        _ = ScanPlayers();
    }

    async void Eject(PlayerDevice d)
    {
        if (job != null) { Ui.Error(this, "Wait for the current task to finish before ejecting."); return; }
        try
        {
            await Task.Run(d.Eject!);
            Select(musicNode);
            MessageBox.Show(this, $"It is now safe to unplug {d.Name}.", "Bortle", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception e) { Ui.Error(this, $"{d.Name} could not be ejected.\n\n{e.Message}"); }
        _ = ScanPlayers();
    }

    // ---- Soulseek ----

    void UpdateNetwork() => network.Text = "Soulseek: " + app.Soulseek.Status;

    void UpdateDownloadsLabel()
    {
        var active = app.Soulseek.Downloads.Count(d => d.IsActive);
        var text = active > 0 ? $"Downloads ({active})" : "Downloads";
        if (downloadsNode.Text != text) downloadsNode.Text = text;
    }

    Task SignIn() => app.Settings.SoulseekUser.Length == 0 || app.Password.Length == 0
        ? ShowPreferences(true) : Connect(quiet: false);

    async Task Connect(bool quiet)
    {
        try { await app.Soulseek.ConnectAsync(app.Settings.SoulseekUser, app.Password); }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Log.Write("Connecting to Soulseek", e);
            if (!quiet && !IsDisposed) Ui.Error(this, app.Soulseek.Status + ".\n\n" + e.Message);
        }
    }

    Task ShowPreferences(bool soulseekPage)
    {
        using var d = new PreferencesDialog(app, soulseekPage);
        if (d.ShowDialog(this) != DialogResult.OK) return Task.CompletedTask;
        if (app.Settings.SoulseekUser.Length == 0) app.Soulseek.Disconnect();
        else if (d.AccountChanged || soulseekPage && !app.Soulseek.IsConnected) return Connect(quiet: false);
        return Task.CompletedTask;
    }

    void About()
    {
        var page = new TaskDialogPage
        {
            Caption = "About Bortle",
            Heading = $"Bortle {Application.ProductVersion.Split('+')[0]}",
            Text = "Music library, Soulseek downloads, and syncing for portable players.\n\nFree software under the GNU General Public License, version 3. Uses Soulseek.NET, NAudio, LAME, TagLib#, NVorbis, Concentus and MediaDevices.",
            Icon = TaskDialogIcon.Information,
        };
        TaskDialog.ShowDialog(this, page);
    }

    // ---- Window ----

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        songs.Focus();
        _ = ScanPlayers();
        if (app.Settings.SoulseekAutoConnect && app.Settings.SoulseekUser.Length > 0 && app.Password.Length > 0) _ = Connect(quiet: true);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Media keys: next, previous, stop, play/pause.
        for (uint k = 0xB0; k <= 0xB3; k++) Native.RegisterHotKey(Handle, (int)k, 0, k);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        for (var k = 0xB0; k <= 0xB3; k++) Native.UnregisterHotKey(Handle, k);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_DEVICECHANGE) { rescanLater.Stop(); rescanLater.Start(); }
        else if (m.Msg == Native.WM_HOTKEY)
            switch ((int)m.WParam)
            {
                case 0xB0: Next(); break;
                case 0xB1: Previous(); break;
                case 0xB2: if (app.Audio.IsPlaying) PlayPause(); break;
                case 0xB3: PlayPause(); break;
            }
        base.WndProc(ref m);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (key == Keys.Space && !(ActiveControlDeep() is TextBoxBase or ButtonBase or CheckedListBox or ComboBox) && !TreeEditing()) { PlayPause(); return true; }
        return base.ProcessCmdKey(ref msg, key);
    }

    bool TreeEditing() => sidebar.SelectedNode?.IsEditing == true;

    Control? ActiveControlDeep()
    {
        Control? c = ActiveControl;
        while (c is ContainerControl { ActiveControl: { } inner }) c = inner;
        return c;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (job != null && !reallyClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            if (Ui.Confirm(this, "Bortle is still working. Stop and exit?") && job != null)
            {
                // Closes once the job has stopped cleanly.
                reallyClose = true;
                job.Cancel();
            }
            else if (job == null) BeginInvoke(Close);
        }
        base.OnFormClosing(e);
    }

    // ---- For the automated check ----

    internal IEnumerable<(string Name, Action Show)> PagesForTest()
    {
        yield return ("music", () => Select(musicNode));
        yield return ("browser", () => showBrowser.Checked = true);
        yield return ("albums", () => Select(albumsNode));
        yield return ("soulseek", () => Select(searchNode));
        yield return ("downloads", () => Select(downloadsNode));
        if (playersNode.Nodes.Count > 0) yield return ("player", () => Select(playersNode.Nodes[0]));
        if (playlistsNode.Nodes.Count > 0) yield return ("playlist", () => Select(playlistsNode.Nodes[0]));
    }
}
