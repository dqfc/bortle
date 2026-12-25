namespace Bortle.Core;

/// <summary>What plays next, including shuffle and repeat.</summary>
public sealed class PlayQueue(Random? random = null)
{
    readonly Random random = random ?? new Random();
    List<Track> source = [];
    List<Track> order = [];
    int position = -1;

    public Track? Current => position >= 0 && position < order.Count ? order[position] : null;
    public bool Shuffle { get; private set; }

    public void Start(IEnumerable<Track> tracks, Track? first)
    {
        source = tracks.ToList();
        Arrange(first);
    }

    public void SetShuffle(bool on)
    {
        if (Shuffle == on) return;
        Shuffle = on;
        if (Current is { } c) Arrange(c);
    }

    void Arrange(Track? first)
    {
        order = [.. source];
        if (Shuffle)
        {
            random.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(order));
            if (first != null && order.Remove(first)) order.Insert(0, first);
        }
        position = order.Count == 0 ? -1 : first == null ? 0 : Math.Max(0, order.IndexOf(first));
    }

    public void PlayNext(IEnumerable<Track> tracks)
    {
        var list = tracks.ToList();
        order.InsertRange(position + 1, list);
        source.AddRange(list);
    }

    /// <param name="automatic">The song ended by itself, as opposed to the user pressing Next.</param>
    public Track? Next(RepeatMode repeat, bool automatic)
    {
        if (automatic && repeat == RepeatMode.One) return Current;
        if (position + 1 < order.Count) position++;
        else if (repeat != RepeatMode.Off && order.Count > 0)
        {
            if (Shuffle) Arrange(null);
            position = 0;
        }
        else return null;
        return Current;
    }

    public Track? Previous()
    {
        if (position > 0) position--;
        return Current;
    }

    public void Remove(IEnumerable<Track> tracks)
    {
        foreach (var t in tracks)
        {
            source.RemoveAll(x => x == t);
            for (int i; (i = order.IndexOf(t)) >= 0;)
            {
                order.RemoveAt(i);
                if (i <= position) position--;
            }
        }
    }
}
