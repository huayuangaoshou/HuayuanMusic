using System.Diagnostics;

namespace HuayuanPreview.R2;

// Owned by the UI thread. The writer does its network work off the UI thread.
internal sealed class FavoriteSync(
    Func<string, bool> readConfirmed,
    Func<string, bool> canWrite,
    Func<string, CancellationToken, Task<bool>>? writeToggle,
    Action<string> changed,
    Action<string, Exception?> failed,
    Func<string, bool, CancellationToken, Task<bool>>? writeTarget = null,
    StringComparer? keyComparer = null)
{
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromMilliseconds(500);
    private readonly Dictionary<string, Intent> pending = new(keyComparer ?? StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim writer = new(1);
    private long lastWrite;
    private bool stopping;

    private sealed class Intent(bool confirmed)
    {
        internal bool Confirmed = confirmed;
        internal bool Target = confirmed;
        internal long LastClick;
        internal Task Work = Task.CompletedTask;
    }

    internal bool HasPending => pending.Count > 0;

    internal bool IsFavorite(string key) =>
        pending.TryGetValue(key, out var intent) ? intent.Target : readConfirmed(key);

    internal void Toggle(string key)
    {
        if (stopping) return;
        if (!pending.TryGetValue(key, out var intent))
        {
            intent = new Intent(readConfirmed(key));
            pending.Add(key, intent);
            intent.Target = !intent.Confirmed;
            intent.LastClick = Stopwatch.GetTimestamp();
            intent.Work = SyncAsync(key, intent);
        }
        else
        {
            intent.Target = !intent.Target;
            intent.LastClick = Stopwatch.GetTimestamp();
        }
        changed(key);
    }

    private async Task SyncAsync(string key, Intent intent)
    {
        Exception? error = null;
        bool rejected = false;
        try
        {
            while (true)
            {
                var quiet = QuietPeriod - Stopwatch.GetElapsedTime(intent.LastClick);
                if (quiet > TimeSpan.Zero)
                {
                    await Task.Delay(quiet);
                    continue;
                }

                if (intent.Target == intent.Confirmed) break;
                await writer.WaitAsync();
                try
                {
                    var elapsed = Stopwatch.GetElapsedTime(Math.Max(lastWrite, intent.LastClick));
                    if (elapsed < QuietPeriod)
                    {
                        await Task.Delay(QuietPeriod - elapsed);
                        continue;
                    }
                    if (intent.Target == intent.Confirmed) break;
                    if (!canWrite(key)) throw new UnauthorizedAccessException("收藏账号已切换或断开");

                    var requested = intent.Target;
                    var observedClick = intent.LastClick;
                    using var deadline = new CancellationTokenSource(DesignTokens.ProviderUiTimeout);
                    lastWrite = Stopwatch.GetTimestamp();
                    intent.Confirmed = writeTarget is null ? await writeToggle!(key, deadline.Token) :
                        await writeTarget(key, requested, deadline.Token);
                    if (intent.LastClick == observedClick)
                    {
                        rejected = requested != intent.Confirmed;
                        break;
                    }
                }
                finally { writer.Release(); }
            }
        }
        catch (Exception failure)
        {
            error = failure;
        }
        finally
        {
            pending.Remove(key);
            changed(key);
        }

        if (rejected || error != null) failed(key, error);
    }

    internal Task FinishAsync()
    {
        stopping = true;
        return Task.WhenAll(pending.Values.Select(intent => intent.Work));
    }
}
