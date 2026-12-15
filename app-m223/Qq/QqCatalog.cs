using HuayuanMusic.Provider.Contracts;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace HuayuanMusic.Provider.Qq;

public sealed record QqCatalogCard(long Id, string Title, string Subtitle, string? Cover, long ListenCount = 0);
public sealed record QqRankingGroup(string Title, QqCatalogCard[] Cards);
public sealed record QqPlaylistPage(QqTrack[] Tracks, int NextOffset, bool HasMore);

public sealed partial class QqProvider
{
    private const int PlaylistPageSize = 50;
    private const int MaxArtworkBytes = 8 * 1024 * 1024;

    public async Task<QqRankingGroup[]> RankingsAsync(CancellationToken ct)
    {
        using var document = await PostAsync(QqProtocol.Toplists(), ct).ConfigureAwait(false);
        return Items(Data(document.RootElement, "排行榜"), "group")
            .Select(group => new QqRankingGroup(Title(Text(group, "groupName")),
                Items(group, "toplist").Select(item => new QqCatalogCard(Id(item, "topId"),
                    Title(Text(item, "title")), First(Text(item, "update_time"), Text(item, "updateTime")),
                    ArtworkUrl(First(Text(item, "headPicUrl"), Text(item, "frontPicUrl")))))
                .Where(card => card.Id > 0 && card.Title.Length > 0).DistinctBy(card => card.Id).ToArray()))
            .Where(group => group.Cards.Length > 0).ToArray();
    }

    public async Task<QqTrack[]> RankingTracksAsync(long id, CancellationToken ct)
    {
        using var detail = await PostAsync(QqProtocol.Toplist(id), ct).ConfigureAwait(false);
        var ranked = Items(Require(Data(detail.RootElement, "榜单"), "data"), "song")
            .Where(item => Id(item, "songId") > 0).DistinctBy(item => Id(item, "songId")).Take(100)
            .ToDictionary(item => Id(item, "songId"), item => Text(item, "albumMid"));
        var ids = ranked.Keys.ToArray();
        if (ids.Length == 0) return [];

        using var info = await PostAsync(QqProtocol.TrackInfo(ids), ct).ConfigureAwait(false);
        var tracks = new Dictionary<long, QqTrack>();
        foreach (var item in Items(Data(info.RootElement, "榜单歌曲"), "tracks"))
        {
            var songId = Id(item, "id");
            if (ranked.TryGetValue(songId, out var rankAlbum) && ReadTrack(item, fallbackAlbumMid: rankAlbum) is { } track)
                tracks.TryAdd(songId, track);
        }
        if (tracks.Count == 0) throw new InvalidDataException("QQ 榜单歌曲缺少曲目信息");
        return ids.Where(tracks.ContainsKey).Select(id => tracks[id]).DistinctBy(track => track.Mid).ToArray();
    }

    public async Task<QqCatalogCard[]> RecommendationsAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, QqProtocol.Plaza());
        request.Headers.Referrer = new Uri("https://c.y.qq.com/");
        request.Headers.TryAddWithoutValidation("Origin", "https://c.y.qq.com");
        using var document = await ReadJsonAsync(request, ct).ConfigureAwait(false);
        var root = document.RootElement;
        if (Id(root, "code", -1) != 0) throw new InvalidDataException("QQ 推荐歌单暂时不可用");
        return Items(Require(root, "data"), "list").Select(item => new QqCatalogCard(
                Id(item, "dissid"), Title(Text(item, "dissname")), Title(Text(Property(item, "creator"), "name")),
                ArtworkUrl(Text(item, "imgurl")), Id(item, "listennum")))
            .Where(card => card.Id > 0 && card.Title.Length > 0).DistinctBy(card => card.Id).Take(8).ToArray();
    }

    public PlaylistPager<QqTrack> OpenPlaylist(long id) =>
        new(requests.Capture(), async (offset, ct) =>
        {
            var page = await PlaylistTracksAsync(id, offset, ct);
            return new(page.Tracks, page.NextOffset, page.HasMore);
        });

    public Task<QqPlaylistPage> PlaylistTracksAsync(long id, int offset, CancellationToken ct) =>
        requests.Catalog.ReadAsync("playlist", id.ToString(CultureInfo.InvariantCulture), offset, ct,
            token => ReadPlaylistTracksAsync(id, offset, PlaylistPageSize, token),
            value => value with { Tracks = [.. value.Tracks] });

    private async Task<QqPlaylistPage> ReadPlaylistTracksAsync(long id, int offset, int count, CancellationToken ct, QqSession? boundSession = null, long? expectedTotal = null)
    {
        using var document = await PostAsync(QqProtocol.Playlist(id, offset, count), ct, boundSession).ConfigureAwait(false);
        if (boundSession != null) CheckGateway(document.RootElement);
        var data = Data(document.RootElement, "歌单", boundSession);
        if (boundSession != null && (Id(data, "code", -1) != 0 || Id(data, "tid", id) != id))
            throw new InvalidDataException("QQ 红心歌单响应无效");
        if (Id(data, "code") != 0) throw new InvalidDataException("QQ 歌单暂时不可用");
        if (boundSession == null && (Property(data, "songlist").ValueKind != JsonValueKind.Array ||
            Property(data, "tid").ValueKind != JsonValueKind.Undefined && Id(data, "tid") != id))
            throw new InvalidDataException("QQ 歌单响应无效");
        if (boundSession != null && Property(data, "songlist").ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("QQ 红心列表缺少歌曲数据");
        var items = Items(data, "songlist").ToArray();
        var next = offset + items.Length;
        if (boundSession != null && items.Length == 0 && (Id(data, "total_song_num") > next ||
            Id(data, "hasmore") > 0 || Property(data, "hasmore").ValueKind == JsonValueKind.True))
            throw new InvalidDataException("QQ 红心分页不完整");
        var more = Property(data, "hasmore");
        var hasMore = more.ValueKind is JsonValueKind.Number or JsonValueKind.String ? Id(data, "hasmore") != 0
            : more.ValueKind == JsonValueKind.True || Id(data, "total_song_num") > next ||
              more.ValueKind == JsonValueKind.Undefined && items.Length == count;
        if (boundSession == null && (items.Length > count || items.Length == 0 && hasMore))
            throw new InvalidDataException("QQ 歌单分页无效");
        if (expectedTotal is long total)
        {
            if (Id(data, "total_song_num", total) != total || next > total || items.Length > count)
                throw new InvalidDataException("QQ 红心分页总数不一致");
            hasMore = more.ValueKind switch
            {
                JsonValueKind.Undefined => next < total,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ when Id(data, "hasmore", -1) is 0 or 1 => Id(data, "hasmore") == 1,
                _ => throw new InvalidDataException("QQ 红心分页标记无效")
            };
            if (hasMore != (next < total))
                throw new InvalidDataException("QQ 红心分页与目录数量冲突");
        }
        if (boundSession != null && !hasMore && Id(data, "total_song_num", next) != next)
            throw new InvalidDataException("QQ 红心分页总数不一致");
        return new(items.Select(item => ReadTrack(item, preferTitle: true)).OfType<QqTrack>().ToArray(),
            next, items.Length > 0 && hasMore);
    }

    public CancellationToken ArtworkLifetime => requests.Capture();

    public async Task<MemoryStream> OpenArtworkAsync(string source, CancellationToken ct)
    {
        var address = ArtworkUrl(source) ?? throw new InvalidDataException("封面地址不在白名单内");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Referrer = new Uri(QqProtocol.Referer);
        request.Headers.TryAddWithoutValidation("User-Agent", QqProtocol.Agent);
        using var response = await api.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaxArtworkBytes)
            throw new InvalidDataException("QQ 封面超出大小限制");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var result = new MemoryStream();
        try
        {
            var bytes = new byte[16384];
            int count;
            while ((count = await stream.ReadAsync(bytes, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (result.Length + count > MaxArtworkBytes) throw new InvalidDataException("QQ 封面超出大小限制");
                result.Write(bytes, 0, count);
            }
            result.Position = 0;
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static string? ArtworkUrl(string source)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var url) || !string.IsNullOrEmpty(url.UserInfo) ||
            !TencentImage(url) || url.Scheme is not ("https" or "http") || !url.IsDefaultPort)
            return null;
        return new UriBuilder(url) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri.AbsoluteUri;
    }

    // Covers album art (qpic.y.qq.com) and comment avatars (pic6.y.qq.com / y.gtimg.cn).
    private static bool TencentImage(Uri url) =>
        url.Host.Equals("y.qq.com", StringComparison.OrdinalIgnoreCase) ||
        url.Host.EndsWith(".y.qq.com", StringComparison.OrdinalIgnoreCase) ||
        url.Host.Equals("y.gtimg.cn", StringComparison.OrdinalIgnoreCase) ||
        url.Host.EndsWith(".gtimg.cn", StringComparison.OrdinalIgnoreCase);

    private static QqTrack? ReadTrack(JsonElement item, bool preferTitle = false, string fallbackAlbumMid = "")
    {
        var mid = Text(item, "mid");
        var name = Text(item, "name");
        var title = Text(item, "title");
        if (string.IsNullOrWhiteSpace(mid)) return null;
        var album = Property(item, "album");
        var albumMid = new[] { Text(album, "mid"), Text(item, "albumMid"), fallbackAlbumMid }
            .FirstOrDefault(ValidMid) ?? "";
        return new(mid, Title(preferTitle ? First(title, name) : First(name, title)), Singers(item),
            Title(Text(album, "name")), Number(item, "interval"), AlbumCover(albumMid),
            Number(Property(item, "pay"), "pay_play") != 0, First(Text(Property(item, "file"), "media_mid"), mid))
        {
            SongId = Id(item, "id"),
            SingerMid = Property(item, "singer") is { ValueKind: JsonValueKind.Array } singers
                ? singers.EnumerateArray().Select(singer => Text(singer, "mid")).FirstOrDefault(ValidMid) ?? "" : "",
            AlbumMid = albumMid
        };
    }

    private static JsonElement Property(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) ? value : default;

    private static JsonElement.ArrayEnumerator Items(JsonElement element, string key) =>
        Property(element, key) is { ValueKind: JsonValueKind.Array } items ? items.EnumerateArray()
            : throw new InvalidDataException($"QQ 响应缺少列表 {key}");

    private static long Id(JsonElement element, string key, long fallback = 0)
    {
        var value = Property(element, key);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out number)) return number;
        return fallback;
    }

    private static string First(string a, string b) => string.IsNullOrWhiteSpace(a) ? b : a;
    private static string Title(string value) => WebUtility.HtmlDecode(value).Trim();
}
