using Bortle.Core;

namespace Bortle.Tests;

public class PlayQueueTests
{
    readonly List<Track> songs = Enumerable.Range(1, 5).Select(i => new Track { Title = i.ToString() }).ToList();
    readonly PlayQueue queue = new(new Random(1));

    [Fact]
    public void PlaysInOrderThenStops()
    {
        queue.Start(songs, songs[3]);
        Assert.Same(songs[4], queue.Next(RepeatMode.Off, true));
        Assert.Null(queue.Next(RepeatMode.Off, true));
        Assert.Same(songs[0], queue.Next(RepeatMode.All, true));
    }

    [Fact]
    public void RepeatOneStillLetsTheUserSkip()
    {
        queue.Start(songs, songs[0]);
        Assert.Same(songs[0], queue.Next(RepeatMode.One, true));
        Assert.Same(songs[1], queue.Next(RepeatMode.One, false));
    }

    [Fact]
    public void ShufflePlaysEverySongOnceAndUnshuffleKeepsThePlace()
    {
        queue.SetShuffle(true);
        queue.Start(songs, songs[2]);
        var heard = new List<Track> { queue.Current! };
        while (queue.Next(RepeatMode.Off, true) is { } t) heard.Add(t);
        Assert.Same(songs[2], heard[0]);
        Assert.Equal(5, heard.Distinct().Count());
        queue.Start(songs, songs[1]);
        queue.SetShuffle(false);
        Assert.Same(songs[2], queue.Next(RepeatMode.Off, false));
    }

    [Fact]
    public void PlayNextAndRemove()
    {
        queue.Start(songs, songs[0]);
        queue.PlayNext([songs[4]]);
        Assert.Same(songs[4], queue.Next(RepeatMode.Off, false));
        queue.Remove([songs[1]]);
        Assert.Same(songs[2], queue.Next(RepeatMode.Off, false));
    }
}
