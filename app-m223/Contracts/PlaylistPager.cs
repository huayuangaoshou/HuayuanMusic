namespace HuayuanMusic.Provider.Contracts;

public sealed record PlaylistPage<T>(T[] Tracks, int NextOffset, bool HasMore);

/// <summary>One reader per open playlist. Offsets count source slots, including unavailable songs.</summary>
public sealed class PlaylistPager<T>(CancellationToken session,
    Func<int, CancellationToken, Task<PlaylistPage<T>>> fetch)
{
    private int busy;
    public int Offset { get; private set; }
    public bool HasMore { get; private set; } = true;
    public bool IsCurrent => !session.IsCancellationRequested;

    public async Task<bool> ReadNextAsync(Action<T[]> publish, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref busy, 1) != 0) return false;
        try
        {
            if (!HasMore) return false;
            var page = await SessionRequests.RunAsync(session, ct, token => fetch(Offset, token));
            ct.ThrowIfCancellationRequested();
            SessionRequests.Demand(session);
            if (page.NextOffset < Offset || (page.HasMore && page.NextOffset == Offset)
                || page.Tracks.Length > page.NextOffset - Offset)
                throw new InvalidDataException("歌单分页位置无效");
            publish(page.Tracks);
            Offset = page.NextOffset;
            HasMore = page.HasMore;
            return true;
        }
        finally { Volatile.Write(ref busy, 0); }
    }
}
