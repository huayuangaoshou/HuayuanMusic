using System.Net;
using KuGou.Net.Infrastructure.Http;
using KuGou.Net.Infrastructure.Http.Handlers;
using KuGou.Net.Protocol.Raw;
using KuGou.Net.Protocol.Session;
using System.Text.Json;
using KuGou.Net.Abstractions.Models;
using KuGou.Net.Clients;

namespace HuayuanMusic.Provider.Kugou;

public sealed record DesktopComment(long Id, string Author, string Time, string Body, string? Avatar, int Likes);
public sealed record DesktopCommentPage(DesktopComment[] Hot, DesktopComment[] Latest, int Total, bool More, bool PlatformHot, string Source, long MixId);

public sealed partial class DirectSdkGateway
{
    public Task<DesktopCommentPage?> ReadDesktopCommentsAsync(string trackId, int page, CancellationToken ct) =>
        DesktopRead<DesktopCommentPage?>(async sdk =>
        {
            if (page < 1 || !catalog.TryGetValue(trackId, out var track)) return null;
            var mixId = track.AlbumAudioId;
            var alreadyResolved = mixId <= 0;
            if (alreadyResolved)
            {
                mixId = await ResolveMixIdAsync(track).ConfigureAwait(false);
                if (mixId <= 0) return null;
                CacheMixId(mixId);
            }

            using var publicHttp = new HttpClient(new KgSignatureHandler(new KgSessionManager(new CookieContainer()))
            {
                InnerHandler = new DesktopSdkWire(ct)
            }) { Timeout = TimeSpan.FromSeconds(5) };
            var main = new CommentClient(new RawCommentApi(new KgHttpTransport(publicHttp, 1)));
            DesktopCommentPage result;
            try
            {
                result = await PullWithFallbackAsync(mixId).ConfigureAwait(false);
            }
            catch (InvalidDataException) when (page == 1 && !alreadyResolved && !ct.IsCancellationRequested)
            {
                var canonical = await ResolveMixIdAsync(track).ConfigureAwait(false);
                if (canonical <= 0 || canonical == mixId) throw;
                CacheMixId(canonical);
                return await PullWithFallbackAsync(canonical).ConfigureAwait(false);
            }

            if (page == 1 && !alreadyResolved && result is { Total: 0, Hot.Length: 0, Latest.Length: 0 })
            {
                var canonical = await ResolveMixIdAsync(track).ConfigureAwait(false);
                if (canonical > 0 && canonical != mixId)
                {
                    CacheMixId(canonical);
                    return await PullWithFallbackAsync(canonical).ConfigureAwait(false);
                }
            }
            return result;

            async Task<long> ResolveMixIdAsync(CatalogTrack source)
            {
                ct.ThrowIfCancellationRequested();
                var metadata = await sdk.Songs.GetPrivilegeLiteAsync(source.Id, Number(source.AlbumId)).ConfigureAwait(false);
                var exact = metadata?.FirstOrDefault(item => item.AlbumAudioId > 0 &&
                    string.Equals(item.Hash, source.Id, StringComparison.OrdinalIgnoreCase));
                return exact?.AlbumAudioId ?? 0;
            }

            void CacheMixId(long id) => catalog[trackId] = track with { AlbumAudioId = id };

            async Task<DesktopCommentPage> PullWithFallbackAsync(long id)
            {
                try
                {
                    return await PullCommentsAsync(main, id, page, mainApp: true, ct).ConfigureAwait(false);
                }
                catch (Exception error) when (!ct.IsCancellationRequested &&
                    error is HttpRequestException or JsonException or InvalidDataException or TaskCanceledException)
                {
                    return await PullCommentsAsync(sdk.Comments, id, page, mainApp: false, ct).ConfigureAwait(false);
                }
            }
        }, ct);

    private static async Task<DesktopCommentPage> PullCommentsAsync(CommentClient client, long mixId, int page, bool mainApp, CancellationToken ct)
    {
        const int pageSize = 20;
        var raw = await client.GetMusicCommentsRawAsync(Number(mixId), page, pageSize, mainApp).ConfigureAwait(false);
        var response = CommentClient.ParseMusicComments(raw);
        if (response == null) throw new InvalidDataException("酷狗评论响应为空");
        if (response.Status.HasValue && response.Status != 1)
        {
            var errorCode = response.ErrorCode;
            if (errorCode == null && raw.TryGetProperty("err_code", out var code) &&
                code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var value))
                errorCode = value;
            throw new InvalidDataException($"酷狗评论查询未成功 (status={response.Status}, errcode={errorCode?.ToString() ?? "unknown"})");
        }
        var latest = ConvertComments(response.Comments ?? []);
        DesktopComment[] hot = [];
        if (page == 1)
        {
            hot = ReadHot(raw);
            var categories = response.ClassifyList ?? [];
            var category = categories.FirstOrDefault(item => item.Label.Contains("热评") || item.Label.Contains("精彩"))
                ?? categories.FirstOrDefault();
            if (hot.Length == 0 && latest.Length > 0 && category != null)
            {
                try
                {
                    var sorted = await client.GetMusicCommentClassifyAsync(Number(mixId), Number(category.Id), pageSize: 8, sort: 2, mainApp: mainApp)
                        .ConfigureAwait(false);
                    var popular = CommentClient.ParseMusicComments(sorted);
                    if (popular?.Status == 1) hot = ConvertComments(popular.Comments ?? []);
                }
                catch (Exception error) when (error is HttpRequestException or JsonException && !ct.IsCancellationRequested) { }
            }
        }
        bool official = hot.Length > 0;
        if (page == 1 && !official)
            hot = latest.Where(item => item.Likes > 0).OrderByDescending(item => item.Likes).Take(4).ToArray();
        var total = Math.Max(response.Count, response.CombineCount);
        var more = latest.Length > 0 && (response.MaxPage > page || total > page * pageSize);
        return new(hot.Take(8).ToArray(), latest, total, more, official, mainApp ? "main" : "concept", mixId);
    }


    private static DesktopComment[] ReadHot(JsonElement raw)
    {
        if (raw.ValueKind != JsonValueKind.Object) return [];
        if (raw.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object) raw = data;
        foreach (var key in new[] { "hot_list", "hot_comment_list", "hot_comments", "top_list" })
        {
            if (!raw.TryGetProperty(key, out var items) || items.ValueKind != JsonValueKind.Array) continue;
            return ConvertComments(items.EnumerateArray().Take(8)
                .Select(CommentClient.ParseMusicComment)
                .OfType<MusicCommentItem>());
        }
        return [];
    }

    private static DesktopComment[] ConvertComments(IEnumerable<MusicCommentItem> items) => items
        .Where(item => !string.IsNullOrWhiteSpace(item.Content))
        .Select(item => new DesktopComment(item.Id, item.UserName, item.AddTime, item.Content,
            Provider.Contracts.ArtworkUrl.Normalize(item.UserPic), Math.Max(item.Like?.Count ?? 0, item.Like?.LikeNum ?? 0)))
        .ToArray();

}
