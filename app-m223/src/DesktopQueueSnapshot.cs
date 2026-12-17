using System.Security.Cryptography;
using System.Text.Json;
using HuayuanMusic.Provider.Kugou;
using HuayuanMusic.Provider.Netease;
using HuayuanMusic.Provider.Qq;
using KugouAvaloniaPlayer.Models;
using KugouAvaloniaPlayer.Services;
using KugouAvaloniaPlayer.ViewModels;

namespace HuayuanPreview;

internal sealed partial class CorePlaybackAdapter
{
    internal static Guid[] DuplicateEntries(IEnumerable<(Guid Entry,string Key)> rows, Guid current)
    {
        var keep = new Dictionary<string,Guid>(StringComparer.Ordinal);
        var remove = new List<Guid>();
        foreach (var (entry,key) in rows)
        {
            if (string.IsNullOrWhiteSpace(key) || keep.TryAdd(key,entry)) continue;
            if (entry == current)
            {
                remove.Add(keep[key]);
                keep[key] = entry;
            }
            else remove.Add(entry);
        }
        return remove.ToArray();
    }

    internal sealed record QueueUndo(SongItem[] Visible, SongItem[] Original, PlayMode Mode,
        Guid Selection, HashSet<Guid> Removed)
    {
        public bool Matches(IEnumerable<Guid> entries, PlayMode mode) =>
            Mode == mode && Visible.Select(s=>s.QueueEntryId).Where(id=>!Removed.Contains(id)).SequenceEqual(entries);

        public SongItem[] Survivors(SongItem[] order) =>
            order.Where(s=>!Removed.Contains(s.QueueEntryId)).ToArray();
    }

    // A sorted list is a new playback context even when every song occurs the same number of times.
    internal static bool SameQueueOrder(IEnumerable<string> original, IEnumerable<string> requested) =>
        original.SequenceEqual(requested, StringComparer.Ordinal);

    // Follow visible playback order, including shuffle. Never match a duplicate by track ID.
    internal static Guid SelectSurvivor(Guid selected, IEnumerable<Guid> order, Func<Guid, bool> available)
    {
        if (selected != Guid.Empty && available(selected)) return selected;
        Guid first = Guid.Empty, previous = Guid.Empty;
        bool passed = false;
        foreach (var id in order)
        {
            if (id == selected) { passed = true; continue; }
            if (!available(id)) continue;
            if (passed) return id;
            if (first == Guid.Empty) first = id;
            previous = id;
        }
        return passed ? previous : first;
    }

    private const string GuestScope = "guest";
    // Only identify a saved login instance. Never persist account numbers or usable grants.
    private static string QueueScope(byte[] protectedSession) =>
        Convert.ToHexString(SHA256.HashData(protectedSession));

    private sealed record QueueReference(string? Scope, QqTrack? Qq, NeteaseTrack? Netease)
    {
        internal static QueueReference From(QqTrack source, string? scope) =>
            new(scope, source with { Cover = null }, null);
        internal static QueueReference From(NeteaseTrack source, string? scope) =>
            new(scope, null, source with { Cover = null });

        private static bool Mid(string? value) => value is { Length: > 0 and <= 32 } && value.All(char.IsAsciiLetterOrDigit);

        internal bool Valid() => Scope != null && (Scope == GuestScope ||
            Scope.Length == 64 && Scope.All(Uri.IsHexDigit)) && (Qq,Netease) switch
        {
            ({ Cover: null, Title.Length: > 0, Seconds: >= 0, SongId: >= 0 } q, null) =>
                Mid(q.Mid) && Mid(q.MediaMid) && q.Artist != null && q.Album != null,
            (null, { Cover: null, Id: > 0, Title.Length: > 0, Seconds: >= 0 } n) =>
                n.Artist != null && n.Album != null,
            _ => false
        };

        internal bool Matches(bool signedIn, string? current) =>
            Scope == GuestScope || (signedIn && current != null && Scope == current);
    }

    private sealed record SavedEntry(Guid Entry, int LocalTrack, CatalogTrack? Online, QueueReference? Reference = null);
    private sealed record SavedQueue(string? Account, Guid Selected, PlayMode Mode, SavedEntry[] Entries, Guid[] Original,
        double PositionSeconds = 0, bool WasPlaying = false, int Version = 1)
    {
        internal static SavedQueue Capture(string? account, Guid current, PlayMode mode, SavedEntry[] captured,
            Guid[] original, double position, bool playing, IEnumerable<Guid> visible)
        {
            var selected = current;
            if (current != Guid.Empty && !captured.Any(entry => entry.Entry == current))
            {
                var kept = captured.Select(entry => entry.Entry).ToHashSet();
                selected = SelectSurvivor(current, visible, kept.Contains);
            }
            var same = selected != Guid.Empty && selected == current;
            return new SavedQueue(account, selected, mode, captured, original,
                same ? position : 0, same && playing, Version: 2);
        }

        internal static SavedQueue? Read(string text)
        {
            var saved = JsonSerializer.Deserialize<SavedQueue>(text);
            if (saved?.Entries == null || saved.Original == null || saved.Version is not (1 or 2) ||
                saved.Entries.Length > PlaybackQueueManager.MaxQueueSize ||
                !Enum.IsDefined(saved.Mode) || saved.Entries.Any(e => e == null || e.Entry == Guid.Empty ||
                    e.Reference != null && (saved.Version != 2 || e.Online != null || e.LocalTrack != 0)) ||
                saved.Entries.Select(e => e.Entry).Distinct().Count() != saved.Entries.Length) return null;
            return saved;
        }

        internal double ResumePosition(Guid? current) =>
            Selected != Guid.Empty && current == Selected && double.IsFinite(PositionSeconds) && PositionSeconds > 0
                ? PositionSeconds : 0;

        internal (T[] Visible,T[] Original) Order<T>(Dictionary<Guid,T> restored)
        {
            var visible = Entries.Where(e => restored.ContainsKey(e.Entry)).Select(e => restored[e.Entry]).ToArray();
            var original = Original.Where(restored.ContainsKey).Distinct().Select(id => restored[id]).ToArray();
            return (visible, original.Length == visible.Length ? original : visible);
        }
    }
}
