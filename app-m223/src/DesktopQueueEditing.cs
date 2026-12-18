using KugouAvaloniaPlayer.Models;
using KugouAvaloniaPlayer.ViewModels;

namespace HuayuanPreview;

internal sealed partial class CorePlaybackAdapter
{
    private Guid priorityAnchor;
    private Guid[] priorityEntries=[];
    internal Task ArrangeQueueAsync(Guid[] selection, QueuePlacement placement) => Run("Queue:arrange", () =>
    {
        var player = root.Player;
        var current = player.CurrentPlayingSong?.QueueEntryId ?? Guid.Empty;
        var songs = player.PlaybackQueue.ToDictionary(song=>song.QueueEntryId);
        var visible = player.PlaybackQueue.Select(song=>song.QueueEntryId).ToArray();
        var chosen = selection.ToHashSet();
        var ordered = visible.Where(chosen.Contains).ToArray();
        if (!Program.Desktop || ordered.Length != selection.Length)
            throw new InvalidOperationException("队列已变化");
        if(placement==QueuePlacement.Next)
            ordered=ContinuePriority(visible,ordered,current,priorityAnchor,priorityEntries);
        var target = PlaceEntries(visible,ordered,placement,current);
        if (placement == QueuePlacement.Next)
            foreach (var id in ordered)
                if (id != current) Song(Id(songs[id]));
        // In shuffle, manual steps edit the visible sequence only. Next also
        // updates the underlying sequence, as with a single priority entry.
        var original = player.OriginalControlledQueue.Select(s=>s.QueueEntryId).ToArray();
        var underlying = placement == QueuePlacement.Next ? PlaceEntries(original,ordered,placement,current)
            : player.CurrentPlayMode == PlayMode.Shuffle ? original : target;
        if (!target.SequenceEqual(visible) || !underlying.SequenceEqual(original))
        {
            player.EditDesktopQueueOrder(target.Select(id=>songs[id]).ToArray(),underlying.Select(id=>songs[id]).ToArray());
            player.FlushControlledQueue();
        }
        priorityAnchor=current;
        priorityEntries=placement==QueuePlacement.Next ? ordered.Where(id=>id!=current).ToArray() : [];
        return Task.CompletedTask;
    });

    internal async Task<QueueUndo?> RemoveDesktopEntriesAsync(Guid[] ids, bool protectCurrent)
    {
        QueueUndo? undo = null;
        await Run("Queue:remove-range", async () =>
        {
            var player = root.Player;
            var visible = player.PlaybackQueue.ToArray();
            var removed = ids.ToHashSet();
            var current = player.CurrentPlayingSong?.QueueEntryId ?? Guid.Empty;
            if (!Program.Desktop || removed.Count == 0 || visible.Count(s=>removed.Contains(s.QueueEntryId)) != removed.Count ||
                (protectCurrent && removed.Contains(current)))
                throw new InvalidOperationException("队列已变化");
            var edit = new QueueUndo(visible,player.OriginalControlledQueue.ToArray(),player.CurrentPlayMode,current,removed);
            if (removed.Count == visible.Length)
                player.ClearQueueCommand.Execute(null);
            else
            {
                // Retain the current occurrence until all other removals have been applied.
                var remaining = visible.Where(s=>s.QueueEntryId == current || !removed.Contains(s.QueueEntryId)).ToArray();
                if (remaining.Length != visible.Length)
                {
                    var keep = remaining.Select(s=>s.QueueEntryId).ToHashSet();
                    player.EditDesktopQueueOrder(remaining,edit.Original.Where(s=>keep.Contains(s.QueueEntryId)).ToArray());
                }
                if (removed.Contains(current))
                    await player.RemoveFromQueueCommand.ExecuteAsync(remaining.Single(s=>s.QueueEntryId == current));
            }
            if (edit.Matches(player.PlaybackQueue.Select(s=>s.QueueEntryId),player.CurrentPlayMode))
                undo = edit;
            player.FlushControlledQueue();
        });
        return undo;
    }

    internal Task UndoDesktopRemovalAsync(QueueUndo edit) => Run("Queue:undo", () =>
    {
        var player = root.Player;
        if (!Program.Desktop || !edit.Matches(player.PlaybackQueue.Select(s=>s.QueueEntryId),player.CurrentPlayMode) ||
            !edit.Survivors(edit.Original).SequenceEqual(player.OriginalControlledQueue))
            throw new InvalidOperationException("队列已变化");
        var keys = State.Tracks.ToDictionary(t=>t.Id,t=>t.Key);
        foreach (var song in edit.Visible.Where(s=>edit.Removed.Contains(s.QueueEntryId)))
        {
            int id = Id(song);
            if (!keys.TryGetValue(id,out var key) || !CanReuseRegistration(id,key) ||
                Song(id).LocalFilePath != song.LocalFilePath)
                throw new InvalidOperationException("曲目来源已变化");
        }
        player.EditDesktopQueueOrder(edit.Visible,edit.Original);
        if (player.CurrentPlayingSong == null && edit.Selection != Guid.Empty)
            player.SelectQueueSongWithoutAudio(edit.Visible.FirstOrDefault(s=>s.QueueEntryId == edit.Selection));
        player.FlushControlledQueue();
        return Task.CompletedTask;
    });
}
