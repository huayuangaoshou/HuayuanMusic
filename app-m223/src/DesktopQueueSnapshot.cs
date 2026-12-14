using System.Security.Cryptography;
using System.Text.Json;
using HuayuanMusic.Provider.Kugou;
using HuayuanMusic.Provider.Netease;
using HuayuanMusic.Provider.Qq;
using KugouAvaloniaPlayer.Models;
using KugouAvaloniaPlayer.Services;

namespace HuayuanPreview;

internal sealed partial class CorePlaybackAdapter
{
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
