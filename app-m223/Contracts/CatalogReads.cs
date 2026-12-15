namespace HuayuanMusic.Provider.Contracts;

/// <summary>Session-local, read-only catalog data. Never use for grants, media, or writes.</summary>
public sealed class CatalogReads(CancellationToken session, TimeProvider? time = null)
{
    private const int Capacity = 32;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly record struct Key(Type Type, string Operation, string Id, int Offset, bool Retain);
    private sealed record Entry(object Value, long Created);
    private sealed class Pending(CancellationToken session)
    {
        public readonly CancellationTokenSource Stop = CancellationTokenSource.CreateLinkedTokenSource(session);
        public readonly TaskCompletionSource<object> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Readers;
    }

    private readonly object gate = new();
    private readonly Dictionary<Key, Entry> saved = [];
    private readonly Dictionary<Key, Pending> pending = [];

    // A failed decode must not evict a newer successful retry.
    public void Forget<T>(string operation, string id, int offset, T expected) where T : class
    {
        var key = new Key(typeof(T), operation, id, offset, true);
        lock (gate)
            if (saved.TryGetValue(key, out var entry) && ReferenceEquals(entry.Value, expected))
                saved.Remove(key);
    }

    // Without an explicit retention predicate, only concurrent requests share work.
    public async Task<T> ReadAsync<T>(string operation, string id, int offset, CancellationToken ct,
        Func<CancellationToken, Task<T>> fetch, Func<T,T> copy, Func<T,bool>? retain = null) where T : class
    {
        ct.ThrowIfCancellationRequested();
        SessionRequests.Demand(session);
        var key = new Key(typeof(T), operation, id, offset, retain is not null);
        Pending? work = null;
        T? hit = null;
        bool start = false;
        lock (gate)
        {
            if (saved.TryGetValue(key, out var entry))
            {
                if (clock.GetElapsedTime(entry.Created) < Lifetime) hit = (T)entry.Value;
                else saved.Remove(key);
            }
            if (hit is null)
            {
                if (!pending.TryGetValue(key, out work))
                {
                    pending.Add(key, work = new(session));
                    start = true;
                }
                work.Readers++;
            }
        }

        if (work is not null)
        {
            if (start) _ = ProduceAsync(key, work, fetch, retain);
            try
            {
                hit = (T)await SessionRequests.RunAsync(session, ct,
                    token => work.Result.Task.WaitAsync(token)).ConfigureAwait(false);
            }
            finally
            {
                bool abandon;
                lock (gate)
                {
                    abandon = --work.Readers == 0 && pending.GetValueOrDefault(key) == work;
                    if (abandon) pending.Remove(key);
                }
                // Never run cancellation callbacks under the dictionary lock.
                if (abandon)
                {
                    try { await work.Stop.CancelAsync().ConfigureAwait(false); }
                    finally { work.Stop.Dispose(); }
                }
            }
        }
        var result = copy(hit!);
        ct.ThrowIfCancellationRequested();
        SessionRequests.Demand(session);
        return result;
    }

    private async Task ProduceAsync<T>(Key key, Pending work, Func<CancellationToken, Task<T>> fetch,
        Func<T,bool>? retain) where T : class
    {
        bool owner = false;
        try
        {
            var token = work.Stop.Token;
            token.ThrowIfCancellationRequested();
            var result = await fetch(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            bool save = retain?.Invoke(result) == true;
            lock (gate)
            {
                if (pending.GetValueOrDefault(key) != work) return;
                owner = pending.Remove(key);
                if (save && !session.IsCancellationRequested)
                {
                    if (saved.Count >= Capacity) saved.Remove(saved.MinBy(pair => pair.Value.Created).Key);
                    saved[key] = new(result, clock.GetTimestamp());
                }
            }
            work.Result.TrySetResult(result!);
        }
        catch (Exception error)
        {
            lock (gate)
                if (pending.GetValueOrDefault(key) == work) owner = pending.Remove(key);
            work.Result.TrySetException(error);
            _ = work.Result.Task.Exception; // All callers may have left before the failure.
        }
        finally { if (owner) work.Stop.Dispose(); }
    }
}
