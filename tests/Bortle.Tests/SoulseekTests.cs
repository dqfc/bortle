using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Bortle.Core;

namespace Bortle.Tests;

/// <summary>Just enough of the Soulseek server for clients to sign in, search, and find each other.</summary>
sealed class FakeServer : IDisposable
{
    sealed class Peer(Stream stream)
    {
        public string Name = "";
        public int Port;
        public readonly SemaphoreSlim Write = new(1, 1);
        public readonly Stream Stream = stream;
    }

    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly ConcurrentDictionary<string, Peer> peers = new();
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    public FakeServer() { listener.Start(); _ = AcceptAsync(); }

    async Task AcceptAsync()
    {
        try { while (true) _ = ServeAsync(await listener.AcceptTcpClientAsync()); }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
    }

    async Task ServeAsync(TcpClient tcp)
    {
        var me = new Peer(tcp.GetStream());
        try
        {
            while (true)
            {
                var len = new byte[4];
                await me.Stream.ReadExactlyAsync(len);
                var body = new byte[BitConverter.ToInt32(len)];
                await me.Stream.ReadExactlyAsync(body);
                using var r = new BinaryReader(new MemoryStream(body));
                string Str() => Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));
                switch (r.ReadInt32())
                {
                    case 1:
                        me.Name = Str();
                        if (Str() != "secret") { await Send(me, 1, w => { w.Write(false); Put(w, "INVALIDPASS"); }); break; }
                        peers[me.Name] = me;
                        await Send(me, 1, w => { w.Write(true); Put(w, "hi"); PutIp(w); Put(w, "hash"); w.Write(false); });
                        break;
                    case 2: me.Port = r.ReadInt32(); break;
                    case 3:
                        var who = Str();
                        await Send(me, 3, w => { Put(w, who); PutIp(w); w.Write(peers.TryGetValue(who, out var p) ? p.Port : 0); });
                        break;
                    case 18:
                        int token = r.ReadInt32(); string to = Str(), type = Str();
                        if (peers.TryGetValue(to, out var target))
                            await Send(target, 18, w => { Put(w, me.Name); Put(w, type); PutIp(w); w.Write(me.Port); w.Write(token); w.Write(false); });
                        break;
                    case 26:
                        int id = r.ReadInt32(); string query = Str();
                        foreach (var other in peers.Values.Where(p => p != me))
                            await Send(other, 26, w => { Put(w, me.Name); w.Write(id); Put(w, query); });
                        break;
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    static void Put(BinaryWriter w, string s) { var b = Encoding.UTF8.GetBytes(s); w.Write(b.Length); w.Write(b); }
    static void PutIp(BinaryWriter w) => w.Write([1, 0, 0, 127]);

    static async Task Send(Peer p, int code, Action<BinaryWriter> write)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(0); w.Write(code); write(w);
        ms.Position = 0; w.Write((int)ms.Length - 4);
        await p.Write.WaitAsync();
        try { await p.Stream.WriteAsync(ms.ToArray()); } finally { p.Write.Release(); }
    }

    public void Dispose() => listener.Dispose();
}

public sealed class SoulseekTests : IDisposable
{
    readonly TestFiles files = new();
    readonly FakeServer server = new();
    readonly List<SoulseekService> services = [];

    public void Dispose()
    {
        foreach (var s in services) s.Dispose();
        server.Dispose();
        files.Dispose();
    }

    static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    (Library, SoulseekService) User(string name, bool share)
    {
        var s = new Settings { SoulseekUser = name, SoulseekPort = FreePort(), ShareLibrary = share };
        var lib = files.NewLibrary(name, s);
        var service = new SoulseekService(lib, s, files.Dir(name), "127.0.0.1", server.Port);
        services.Add(service);
        return (lib, service);
    }

    [Fact(Timeout = 60000)]
    public async Task SearchesThenDownloadsAWholeAlbum()
    {
        var (aliceLib, alice) = User("alice", share: true);
        aliceLib.Import(files.Mp3("1.mp3", "First Light", "Band", "Record", 1, frames: 3000));
        aliceLib.Import(files.Mp3("2.mp3", "Second Wind", "Band", "Record", 2, frames: 2000));
        await alice.ConnectAsync("alice", "secret");

        var (bobLib, bob) = User("bob", share: false);
        var done = new TaskCompletionSource();
        bob.Completed += (d, path) =>
        {
            lock (bobLib)
            {
                bobLib.Import(path, move: true, hintPath: d.RemotePath);
                if (bobLib.Tracks.Count == 2) done.TrySetResult();
            }
        };
        await bob.ConnectAsync("bob", "secret");

        var found = new TaskCompletionSource<RemoteFolder>();
        _ = bob.SearchAsync("first light", f => found.TrySetResult(f), default);
        var folder = await found.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(("alice", "Record"), (folder.User, folder.Name));
        Assert.Single(folder.Files);
        Assert.DoesNotContain(files.Root, folder.Path);

        var album = await bob.GetFolderAsync(folder);
        Assert.Equal(["01 First Light.mp3", "02 Second Wind.mp3"], album.Select(f => f.Name));
        bob.Enqueue(album);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var got = Assert.Single(bobLib.Albums());
        Assert.Equal(["First Light", "Second Wind"], got.Tracks.Select(t => t.Title));
        for (var i = 0; i < 2; i++)
            Assert.Equal(File.ReadAllBytes(aliceLib.Albums()[0].Tracks[i].Path), File.ReadAllBytes(got.Tracks[i].Path));
        Assert.All(bob.Downloads, d => Assert.Equal(DownloadState.Finished, d.State));
    }

    [Fact(Timeout = 60000)]
    public async Task RefusesFilesThatAreNotShared()
    {
        var (_, alice) = User("alice", share: true);
        var secret = files.Mp3("alice/private.mp3");
        await alice.ConnectAsync("alice", "secret");
        var (_, bob) = User("bob", share: false);
        await bob.ConnectAsync("bob", "secret");
        bob.Enqueue([new RemoteFile("alice", secret, new FileInfo(secret).Length, null, null)]);
        for (var i = 0; i < 300 && bob.Downloads[0].IsActive; i++) await Task.Delay(100);
        Assert.Equal(DownloadState.Failed, bob.Downloads[0].State);
    }

    [Fact(Timeout = 60000)]
    public async Task WrongPasswordIsReported()
    {
        var (_, bob) = User("bob", share: false);
        await Assert.ThrowsAsync<global::Soulseek.LoginRejectedException>(() => bob.ConnectAsync("bob", "nope"));
        Assert.StartsWith("Sign-in failed", bob.Status);
    }

    [Fact]
    public void QueueSurvivesRestart()
    {
        var (_, bob) = User("bob", share: false);
        bob.Enqueue([new RemoteFile("x", @"a\b\song.mp3", 10, null, null)]);
        bob.Dispose();
        var (_, again) = User("bob", share: false);
        Assert.Equal(DownloadState.Queued, Assert.Single(again.Downloads).State);
    }
}
