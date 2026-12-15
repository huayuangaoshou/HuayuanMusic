namespace HuayuanMusic.Provider.Contracts;

/// <summary>One cancellation boundary per provider. Never shares credentials or retries work.</summary>
public sealed class SessionRequests
{
    private sealed class Scope
    {
        public readonly CancellationTokenSource Source = new();
        public CatalogReads Catalog { get; }
        public Scope() => Catalog = new(Source.Token);
    }

    private Scope current = new();
    public CatalogReads Catalog => Volatile.Read(ref current).Catalog;

    public CancellationToken Capture() => Volatile.Read(ref current).Source.Token;

    public void Invalidate()
    {
        var old = Interlocked.Exchange(ref current, new Scope());
        // Mark immediately. Run callbacks outside the provider lock. Retired tokens may
        // still be linking on other threads, so let the source expire with its last user.
        var cancellation = old.Source.CancelAsync();
        if (!cancellation.IsCompletedSuccessfully)
            _ = cancellation.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    public static void Demand(CancellationToken lifetime)
    {
        if (lifetime.IsCancellationRequested) throw new UnauthorizedAccessException("账号会话已变更");
    }

    public static async Task<T> RunAsync<T>(CancellationToken lifetime, CancellationToken caller,
        Func<CancellationToken,Task<T>> send)
    {
        caller.ThrowIfCancellationRequested();
        Demand(lifetime);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, caller);
        T result;
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            result = await send(linked.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (lifetime.IsCancellationRequested && !caller.IsCancellationRequested &&
            ex is OperationCanceledException or IOException or HttpRequestException or ObjectDisposedException)
        {
            throw new UnauthorizedAccessException("账号会话已变更");
        }
        if (lifetime.IsCancellationRequested || caller.IsCancellationRequested)
        {
            if (result is IDisposable disposable) disposable.Dispose();
            caller.ThrowIfCancellationRequested();
            Demand(lifetime);
        }
        return result;
    }
}
