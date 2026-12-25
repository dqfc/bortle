using System.Net;
using System.Net.Sockets;
using Soulseek;
using Directory = System.IO.Directory;
using File = System.IO.File;

namespace Bortle.Core;

public enum DownloadState { Queued, Waiting, Downloading, Finished, Failed, Cancelled }

public sealed class Download
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string User { get; set; } = "";
    public string RemotePath { get; set; } = "";
    public long Size { get; set; }
    public DownloadState State { get; set; }
    public string? Error { get; set; }
    public long Received { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public double Speed { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] internal CancellationTokenSource? Cancel { get; set; }

    public string FileName => RemotePath.Split('\\', '/')[^1];
    public string FolderName => RemotePath.Split('\\', '/') is { Length: > 1 } p ? p[^2] : "";
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsActive => State is DownloadState.Queued or DownloadState.Waiting or DownloadState.Downloading;
}

public sealed record RemoteFile(string User, string Path, long Size, int? Bitrate, int? Seconds)
{
    public string Name => Path.Split('\\', '/')[^1];
    public string Extension => System.IO.Path.GetExtension(Name).ToLowerInvariant();
    public bool Lossless => Extension is ".flac" or ".wav" or ".aif" or ".aiff";
}

/// <summary>Matching files from one folder of one user: usually an album.</summary>
public sealed record RemoteFolder(string User, string Path, IReadOnlyList<RemoteFile> Files, bool FreeSlot, int Queue, int Speed)
{
    public string Name => Path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } p
        ? (p.Length > 1 && p[^1].Length <= 5 && p[^1].StartsWith("CD", StringComparison.OrdinalIgnoreCase) ? $"{p[^2]} ({p[^1]})" : p[^1])
        : Path;
}

/// <summary>Soulseek connection, search, downloads, and optional sharing of the library.</summary>
public sealed class SoulseekService : IDisposable
{
    // Soulseek.NET's licence requires every application to identify itself with its own number.
    const int MinorVersion = 7720501;
    const int MaxSearchResults = 500;

    readonly Library library;
    readonly Settings settings;
    readonly string queueFile;
    readonly string downloadFolder;
    readonly string? server;
    readonly int serverPort;
    readonly Lock gate = new();
    readonly List<Download> downloads;
    readonly SemaphoreSlim connectGate = new(1, 1);

    SoulseekClient? client;
    string password = "";
    bool wantConnected;
    bool disposed;
    CancellationTokenSource reconnect = new();
    IReadOnlyCollection<string> excludedPhrases = [];
    (IReadOnlyList<Track> Source, Dictionary<string, Track> Files)? shareIndex;

    /// <summary>Raised from background threads.</summary>
    public event Action? StatusChanged;
    public event Action? DownloadsChanged;
    /// <summary>A song finished; the argument is its local path.</summary>
    public event Action<Download, string>? Completed;

    public SoulseekService(Library library, Settings settings, string dataFolder, string? server = null, int serverPort = 0)
    {
        this.library = library;
        this.settings = settings;
        this.server = server;
        this.serverPort = serverPort;
        queueFile = Path.Combine(dataFolder, "downloads.json");
        downloadFolder = Path.Combine(dataFolder, "Incoming");
        downloads = JsonStore.Load<List<Download>>(queueFile);
        foreach (var d in downloads.Where(d => d.IsActive)) d.State = DownloadState.Queued;
        library.Changed += OnLibraryChanged;
    }

    public string Status { get; private set; } = "Not connected";
    public bool IsConnected => client?.State.HasFlag(SoulseekClientStates.LoggedIn) == true;
    public IReadOnlyList<Download> Downloads { get { lock (gate) return downloads.ToArray(); } }

    void SetStatus(string text) { Status = text; StatusChanged?.Invoke(); }

    // ---- Connection ----

    public async Task ConnectAsync(string user, string pass)
    {
        Disconnect();
        password = pass;
        wantConnected = true;
        reconnect = new CancellationTokenSource();
        try { await ConnectOnceAsync(user, reconnect.Token).ConfigureAwait(false); }
        catch (LoginRejectedException) { wantConnected = false; throw; }
        catch (Exception) when (wantConnected) { _ = ReconnectAsync(reconnect.Token); throw; }
    }

    async Task ConnectOnceAsync(string user, CancellationToken ct)
    {
        await connectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            SetStatus("Connecting…");
            DropClient();
            var c = new SoulseekClient(MinorVersion, BuildOptions());
            c.ExcludedSearchPhrasesReceived += (_, phrases) => excludedPhrases = phrases;
            c.KickedFromServer += (_, _) =>
            {
                wantConnected = false;
                SetStatus("Signed out: this account signed in somewhere else");
            };
            c.Disconnected += (_, e) =>
            {
                if (client != c) return;
                if (!wantConnected) { if (!Status.StartsWith("Signed out")) SetStatus("Not connected"); return; }
                SetStatus("Connection lost, reconnecting…");
                _ = ReconnectAsync(reconnect.Token);
            };
            try
            {
                if (server != null) await c.ConnectAsync(server, serverPort, user, password, ct).ConfigureAwait(false);
                else await c.ConnectAsync(user, password, ct).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                c.Dispose();
                SetStatus(e is LoginRejectedException ? "Sign-in failed: wrong password, or the name is taken" : "Could not connect");
                throw;
            }
            if (ct.IsCancellationRequested) { c.Dispose(); ct.ThrowIfCancellationRequested(); }
            client = c;
        }
        finally { connectGate.Release(); }
        SetStatus($"Connected as {user}");
        await PublishShareCountsAsync().ConfigureAwait(false);
        List<Download> waiting;
        lock (gate) waiting = downloads.Where(d => d.State == DownloadState.Queued).ToList();
        foreach (var d in waiting) Start(d);
    }

    async Task ReconnectAsync(CancellationToken ct)
    {
        try
        {
            for (var delay = 5; ; delay = Math.Min(delay * 2, 300))
            {
                await Task.Delay(TimeSpan.FromSeconds(delay), ct).ConfigureAwait(false);
                if (!wantConnected || IsConnected) return;
                try { await ConnectOnceAsync(settings.SoulseekUser, ct).ConfigureAwait(false); return; }
                catch (LoginRejectedException) { wantConnected = false; return; }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) { }
    }

    public void Disconnect()
    {
        wantConnected = false;
        reconnect.Cancel();
        DropClient();
        SetStatus("Not connected");
    }

    void DropClient()
    {
        var c = client;
        client = null;
        if (c == null) return;
        try { c.Disconnect(); } catch (Exception e) when (e is SoulseekClientException or ObjectDisposedException) { }
        c.Dispose();
    }

    SoulseekClient Client => IsConnected ? client! : throw new InvalidOperationException("Bortle is not connected to Soulseek.");

    SoulseekClientOptions BuildOptions()
    {
        // The library throws if the port is busy, and searching works without a listener.
        var canListen = PortIsFree(settings.SoulseekPort);
        return new SoulseekClientOptions(
            enableListener: canListen,
            listenPort: settings.SoulseekPort,
            acceptDistributedChildren: false,
            maximumConcurrentUploads: Math.Max(1, settings.UploadSlots),
            messageTimeout: 15000,
            userInfoResolver: (_, _) => Task.FromResult(new UserInfo("Bortle", settings.UploadSlots, 0, settings.ShareLibrary)),
            browseResponseResolver: (_, _) => Task.FromResult(new BrowseResponse(SharedDirectories())),
            directoryContentsResolver: (_, _, _, name) => Task.FromResult(SharedDirectories().Where(d => d.Name == name)),
            searchResponseResolver: AnswerSearch,
            enqueueDownload: AcceptUpload);
    }

    static bool PortIsFree(int port)
    {
        try
        {
            using var l = new TcpListener(IPAddress.Any, port);
            l.Start();
            return true;
        }
        catch (Exception e) when (e is SocketException or ArgumentOutOfRangeException) { return false; }
    }

    // ---- Search ----

    /// <summary>Searches the network. Folders arrive one by one on a background thread.</summary>
    public async Task SearchAsync(string text, Action<RemoteFolder> found, CancellationToken ct)
    {
        var options = new SearchOptions(searchTimeout: 15000, responseLimit: MaxSearchResults, fileLimit: 50000,
            fileFilter: f => AudioFiles.IsAudio(f.Filename));
        await Client.SearchAsync(new SearchQuery(text), response =>
        {
            foreach (var g in response.Files.Where(f => AudioFiles.IsAudio(f.Filename)).GroupBy(f => ParentOf(f.Filename)))
            {
                var files = g.Select(f => ToRemote(response.Username, f.Filename, f)).OrderBy(f => f.Name, Names.Natural).ToList();
                found(new RemoteFolder(response.Username, g.Key, files, response.HasFreeUploadSlot, response.QueueLength, response.UploadSpeed));
            }
        }, options: options, cancellationToken: ct).ConfigureAwait(false);
    }

    /// <summary>Lists every song in a folder, since a search returns only the files whose names matched.</summary>
    public async Task<IReadOnlyList<RemoteFile>> GetFolderAsync(RemoteFolder folder, CancellationToken ct = default)
    {
        var dirs = await Client.GetDirectoryContentsAsync(folder.User, folder.Path, cancellationToken: ct).ConfigureAwait(false);
        return dirs.Where(d => string.Equals(d.Name.TrimEnd('\\'), folder.Path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            .SelectMany(d => d.Files)
            .Where(f => AudioFiles.IsAudio(f.Filename))
            .Select(f => ToRemote(folder.User, folder.Path.TrimEnd('\\') + "\\" + f.Filename.Split('\\')[^1], f))
            .OrderBy(f => f.Name, Names.Natural).ToList();
    }

    static RemoteFile ToRemote(string user, string path, Soulseek.File f) => new(user, path, f.Size, f.BitRate, f.Length);

    static string ParentOf(string path) => path.LastIndexOf('\\') is > 0 and var i ? path[..i] : "";

    // ---- Downloads ----

    public void Enqueue(IEnumerable<RemoteFile> files)
    {
        var added = new List<Download>();
        lock (gate)
        {
            foreach (var f in files)
            {
                if (downloads.Any(d => d.User == f.User && d.RemotePath == f.Path && d.IsActive)) continue;
                downloads.RemoveAll(d => d.User == f.User && d.RemotePath == f.Path);
                var d = new Download { User = f.User, RemotePath = f.Path, Size = f.Size };
                downloads.Add(d);
                added.Add(d);
            }
        }
        SaveQueue();
        if (IsConnected) foreach (var d in added) Start(d);
        DownloadsChanged?.Invoke();
    }

    public void Retry(Download d)
    {
        lock (gate)
        {
            if (d.IsActive || !downloads.Contains(d)) return;
            d.State = DownloadState.Queued;
            d.Error = null;
        }
        if (IsConnected) Start(d);
        SaveQueue();
        DownloadsChanged?.Invoke();
    }

    public void CancelDownload(Download d)
    {
        CancellationTokenSource? cts;
        lock (gate)
        {
            if (!d.IsActive) return;
            d.State = DownloadState.Cancelled;
            cts = d.Cancel;
        }
        // With a transfer running, its own cleanup removes the partial file once it is closed.
        if (cts == null) DeletePartial(d);
        else try { cts.Cancel(); } catch (ObjectDisposedException) { }
        SaveQueue();
        DownloadsChanged?.Invoke();
    }

    public void ClearFinished()
    {
        List<Download> gone;
        lock (gate)
        {
            gone = downloads.Where(d => !d.IsActive).ToList();
            downloads.RemoveAll(d => !d.IsActive);
        }
        foreach (var d in gone) DeletePartial(d);
        SaveQueue();
        DownloadsChanged?.Invoke();
    }

    // The remote name decides only the extension, never where the file goes.
    string LocalPath(Download d)
    {
        var ext = Path.GetExtension(d.FileName).ToLowerInvariant();
        return Path.Combine(downloadFolder, d.Id.ToString("N") + (AudioFiles.Extensions.Contains(ext) ? ext : ".bin"));
    }

    void DeletePartial(Download d)
    {
        try { File.Delete(LocalPath(d) + ".part"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    void SaveQueue()
    {
        lock (gate) JsonStore.Save(queueFile, downloads);
    }

    void Start(Download d)
    {
        CancellationTokenSource cts;
        lock (gate)
        {
            if (d.State != DownloadState.Queued || d.Cancel != null) return;
            d.State = DownloadState.Waiting;
            d.Cancel = cts = new CancellationTokenSource();
        }
        _ = Task.Run(() => RunAsync(d, cts));
    }

    async Task RunAsync(Download d, CancellationTokenSource cts)
    {
        string? finished = null;
        try
        {
            Directory.CreateDirectory(downloadFolder);
            var final = LocalPath(d);
            var part = final + ".part";
            var have = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (have >= d.Size) { File.Delete(part); have = 0; }
            d.Received = have;
            var options = new TransferOptions(
                stateChanged: s =>
                {
                    lock (gate)
                    {
                        if (!d.IsActive) return;
                        d.State = s.Transfer.State.HasFlag(TransferStates.InProgress) ? DownloadState.Downloading : DownloadState.Waiting;
                    }
                    DownloadsChanged?.Invoke();
                },
                progressUpdated: p =>
                {
                    d.Received = p.Transfer.BytesTransferred;
                    d.Speed = p.Transfer.AverageSpeed;
                });
            await Client.DownloadAsync(d.User, d.RemotePath,
                () => Task.FromResult<Stream>(new FileStream(part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read)),
                size: d.Size, startOffset: have, options: options, cancellationToken: cts.Token).ConfigureAwait(false);

            var got = new FileInfo(part).Length;
            if (got != d.Size) throw new IOException("The file arrived incomplete.");
            File.Move(part, final, true);
            finished = final;
            lock (gate) { d.State = DownloadState.Finished; d.Received = got; }
        }
        catch (Exception e)
        {
            lock (gate)
            {
                if (d.State != DownloadState.Cancelled)
                {
                    // Keep going later if only our own connection dropped.
                    var lostServer = !IsConnected && !disposed;
                    d.State = lostServer || disposed ? DownloadState.Queued : DownloadState.Failed;
                    d.Error = lostServer || disposed ? null : Explain(e);
                }
            }
        }
        finally
        {
            lock (gate) d.Cancel = null;
            cts.Dispose();
            if (d.State == DownloadState.Cancelled) DeletePartial(d);
            SaveQueue();
            DownloadsChanged?.Invoke();
        }
        if (finished != null) Completed?.Invoke(d, finished);
        // The connection may have come back while this transfer was winding down.
        else if (d.State == DownloadState.Queued && IsConnected) Start(d);
    }

    static string Explain(Exception e)
    {
        for (var x = e; x != null; x = x.InnerException!)
        {
            switch (x)
            {
                case UserOfflineException: return "The user is offline";
                case TransferSizeMismatchException: return "The user's file has changed; search again";
                case TransferRejectedException: return "The user refused: " + x.Message;
                case TimeoutException: return "The user did not respond";
                case IOException when x is not FileNotFoundException && x.InnerException == null: return x.Message;
            }
            if (x.InnerException == null) return x.Message;
        }
        return e.Message;
    }

    // ---- Sharing ----

    void OnLibraryChanged() => _ = PublishShareCountsAsync();

    /// <summary>Call after the sharing setting changes.</summary>
    public async Task PublishShareCountsAsync()
    {
        try
        {
            if (client is not { } c || !IsConnected) return;
            var files = SharedFiles();
            await c.SetSharedCountsAsync(files.Keys.Select(ParentOf).Distinct().Count(), files.Count).ConfigureAwait(false);
        }
        catch (Exception e) when (e is SoulseekClientException or OperationCanceledException or TimeoutException or InvalidOperationException) { }
    }

    /// <summary>Public name to song. Other users see artist and album folders, never real paths.</summary>
    Dictionary<string, Track> SharedFiles()
    {
        if (!settings.ShareLibrary) return [];
        var tracks = library.Tracks;
        var cached = shareIndex;
        if (cached is { } s && s.Source.SequenceEqual(tracks)) return s.Files;
        var files = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tracks)
            files.TryAdd(string.Join('\\', "Music", Names.Clean(Library.GroupingArtist(t)), Names.Clean(t.DisplayAlbum), Path.GetFileName(t.Path)), t);
        shareIndex = (tracks, files);
        return files;
    }

    static Soulseek.File Describe(string name, Track t) => new(1, name, t.Size, t.Extension.TrimStart('.'),
        [new FileAttribute(FileAttributeType.BitRate, t.Bitrate), new FileAttribute(FileAttributeType.Length, (int)t.Seconds)]);

    IEnumerable<Soulseek.Directory> SharedDirectories() => SharedFiles().GroupBy(f => ParentOf(f.Key))
        .Select(g => new Soulseek.Directory(g.Key, g.Select(f => Describe(Path.GetFileName(f.Value.Path), f.Value)).ToList()));

    Task<SearchResponse> AnswerSearch(string user, int token, SearchQuery query)
    {
        const int limit = 100;
        var terms = query.Terms;
        if (!settings.ShareLibrary || terms.Count == 0 || string.Join("", terms).Length < 3) return Task.FromResult<SearchResponse>(null!);
        var hits = SharedFiles()
            .Where(f => terms.All(x => f.Key.Contains(x, StringComparison.OrdinalIgnoreCase))
                && !query.Exclusions.Any(x => f.Key.Contains(x, StringComparison.OrdinalIgnoreCase))
                && !excludedPhrases.Any(x => f.Key.Contains(x, StringComparison.OrdinalIgnoreCase)))
            .Take(limit).Select(f => Describe(f.Key, f.Value)).ToList();
        if (hits.Count == 0) return Task.FromResult<SearchResponse>(null!);
        var active = client?.Uploads.Count ?? 0;
        return Task.FromResult(new SearchResponse(settings.SoulseekUser, token, active < settings.UploadSlots, 0,
            Math.Max(0, active - settings.UploadSlots), hits));
    }

    Task AcceptUpload(string user, IPEndPoint endpoint, string filename)
    {
        // Only exact names from the share list are served, so a request cannot reach any other file.
        if (!SharedFiles().TryGetValue(filename, out var t) || !File.Exists(t.Path))
            throw new DownloadEnqueueException("File not shared.");
        var c = client ?? throw new DownloadEnqueueException("Not available.");
        if (c.Uploads.Any(u => u.Username == user && u.Filename == filename)) return Task.CompletedTask;
        _ = Task.Run(async () =>
        {
            try { await c.UploadAsync(user, filename, t.Path).ConfigureAwait(false); }
            catch (Exception) { /* the other side sees the failure and can ask again */ }
        });
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        library.Changed -= OnLibraryChanged;
        lock (gate) foreach (var d in downloads) try { d.Cancel?.Cancel(); } catch (ObjectDisposedException) { }
        Disconnect();
        // Interrupted downloads resume the next time Bortle starts.
        lock (gate) foreach (var d in downloads.Where(d => d.IsActive)) d.State = DownloadState.Queued;
        SaveQueue();
    }
}
