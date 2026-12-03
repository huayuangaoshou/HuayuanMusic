using System.Globalization;
using System.Text.Json;

namespace HuayuanMusic.Provider.Qq;

// R44: read-only public comments. Count and lists are independent endpoints; a failure here must never
// surface above the comment drawer (brick principle).
public sealed record QqComment(long Id, string Author, string Body, string? Avatar, int Likes, string Time);

public sealed record QqCommentPage(QqComment[] Hot, QqComment[] Latest, int Total, bool More);

public sealed partial class QqProvider
{
    public async Task<int> GetCommentCountAsync(long songId, CancellationToken ct)
    {
        if (songId <= 0) return 0;
        using var document = await PostAsync(QqProtocol.CommentCount(songId), ct).ConfigureAwait(false);
        var data = Data(document.RootElement, "评论数");
        var response = Property(data, "response");
        return Number(response, "count");
    }

    public async Task<QqComment[]> GetHotCommentsAsync(long songId, int pageNum, string lastSeq, CancellationToken ct)
    {
        if (songId <= 0) return [];
        using var document = await PostAsync(QqProtocol.HotComments(songId, Math.Max(0, pageNum), lastSeq ?? ""), ct)
            .ConfigureAwait(false);
        return ReadCommentList(Data(document.RootElement, "热评"), out _, out _);
    }

    public async Task<QqComment[]> GetNewCommentsAsync(long songId, int pageNum, string lastSeq, CancellationToken ct)
    {
        if (songId <= 0) return [];
        using var document = await PostAsync(QqProtocol.NewComments(songId, Math.Max(0, pageNum), lastSeq ?? ""), ct)
            .ConfigureAwait(false);
        return ReadCommentList(Data(document.RootElement, "最新评论"), out _, out _);
    }

    // Page 1 carries hot + latest + the real total; later pages only append latest comments.
    public async Task<QqCommentPage> CommentsAsync(long songId, int page, string lastSeq, CancellationToken ct)
    {
        if (songId <= 0) return new([], [], 0, false);
        page = Math.Max(1, page);
        var hot = page == 1 ? await GetHotCommentsAsync(songId, 0, "", ct).ConfigureAwait(false) : [];
        using var document = await PostAsync(QqProtocol.NewComments(songId, page - 1, lastSeq ?? ""), ct)
            .ConfigureAwait(false);
        var latest = ReadCommentList(Data(document.RootElement, "最新评论"), out var more, out _);
        var total = page == 1 ? await SafeCountAsync(songId, ct).ConfigureAwait(false) : 0;
        return new(hot, latest, total, more);
    }

    private async Task<int> SafeCountAsync(long songId, CancellationToken ct)
    {
        try { return await GetCommentCountAsync(songId, ct).ConfigureAwait(false); }
        catch (Exception error) when (error is InvalidDataException or IOException or JsonException or HttpRequestException)
        { return 0; }
    }

    private static QqComment[] ReadCommentList(JsonElement data, out bool more, out int total)
    {
        more = false;
        total = 0;
        var list = Property(data, "CommentList");
        if (list.ValueKind != JsonValueKind.Object) return [];
        more = Property(list, "HasMore") is { ValueKind: JsonValueKind.True } ||
               Number(list, "HasMore") != 0;
        total = Number(list, "Total");
        if (Property(list, "Comments") is not { ValueKind: JsonValueKind.Array } comments) return [];
        return comments.EnumerateArray().Select(ReadComment).Where(comment => comment.Id != 0).ToArray();
    }

    private static QqComment ReadComment(JsonElement item)
    {
        var body = Text(item, "Content").Trim();
        return new(Fnv(Text(item, "CmId")), Text(item, "Nick"), body,
            Text(item, "Avatar") is { Length: > 0 } avatar ? avatar : null,
            Number(item, "PraiseNum"), Time(item));
    }

    private static string Time(JsonElement item)
    {
        var raw = Id(item, "PubTime");
        if (raw <= 0) return "";
        var stamp = raw > 1_000_000_000_000 ? raw / 1000 : raw;
        return DateTimeOffset.FromUnixTimeSeconds(stamp).ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    // CmId is an opaque string; a stable 63-bit hash keeps drawer de-duplication deterministic per run.
    private static long Fnv(string value)
    {
        if (string.IsNullOrEmpty(value)) return 0;
        ulong hash = 14695981039346656037;
        foreach (var c in value) hash = (hash ^ c) * 1099511628211;
        return (long)(hash & 0x7FFF_FFFF_FFFF_FFFF);
    }
}
