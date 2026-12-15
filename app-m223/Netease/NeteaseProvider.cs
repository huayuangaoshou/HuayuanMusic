using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using HuayuanMusic.Provider.Contracts;

namespace HuayuanMusic.Provider.Netease;

public sealed record NeteaseTrack(long Id, string Title, string Artist, string Album, int Seconds, string? Cover)
{
    public long ArtistId { get; init; }
    public long AlbumId { get; init; }
    public override string ToString() => $"{Title} · {Artist}";
}

public sealed record NeteasePlaylist(long Id, string Name, string? Cover)
{
    public override string ToString() => Name;
}
public sealed record NeteaseComment(long Id, string Author, DateTimeOffset? Time, string Body, string? Avatar, int Likes);
public sealed record NeteaseCommentPage(NeteaseComment[] Hot, NeteaseComment[] Latest, int Total, bool More);

public sealed record NeteaseArtist(string Name, NeteaseTrack[] Songs);
public sealed record NeteaseAlbum(long Id, string Name, string? Cover, DateTimeOffset? Published);
public sealed record NeteaseAlbumPage(NeteaseAlbum[] Albums, bool More);
public sealed record NeteaseAlbumDetail(NeteaseAlbum Album, NeteaseTrack[] Songs);

public sealed record NeteaseProfile(long Id, string Nickname, string? Avatar);

public sealed record NeteaseSession(string MusicU, string? Nmtid)
{
    public string? CsrfToken { get; init; }
    public override string ToString() => "网易云登录会话";
}
public sealed class NeteaseFavoriteLibrary
{
    internal NeteaseFavoriteLibrary(NeteaseSession session, long uid, IReadOnlySet<long> ids)
    {
        Session = session;
        UserId = uid;
        Ids = ids;
    }

    internal long UserId { get; }
    internal NeteaseSession Session { get; }
    public IReadOnlySet<long> Ids { get; }
}

public sealed class NeteaseLikeRejectedException(long code) : IOException("网易云音乐未确认红心写入")
{
    public long Code { get; } = code;
}

public sealed record NeteaseQrResult(int Code, NeteaseSession? Session);
public sealed record NeteaseMedia(Uri Address, int Fee, int? PreviewStart, int? PreviewEnd);
public sealed class NeteasePreviewDownloadException() : IOException("这首歌仅支持试听，开通相应权限后才能下载");
public sealed class NeteasePlaybackException(string message) : IOException(message);

public sealed class NeteaseProvider : IProviderModule, IProviderPlaylistReader
{
    public const string Identity = "netease";
    private const string DesktopAgent = "Mozilla/5.0 (Windows NT 10.0; WOW64) AppleWebKit/537.36 (KHTML, like Gecko) Safari/537.36 Chrome/91.0.4472.164 NeteaseMusicDesktop/3.1.29.205117";
    private static readonly Uri Web = new("https://music.163.com");
    private static readonly Uri Desktop = new("https://interfacepc.music.163.com");
    private readonly HttpClient api = CreateClient();
    private readonly HttpClient media = CreateClient();
    private readonly string deviceId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    private NeteaseSession? session;
    private readonly object sessionGate = new();
    private readonly SessionRequests requests = new();
    private sealed record VerifiedProfile(NeteaseSession Session, long Id);
    private VerifiedProfile? verifiedProfile;

    public string ProviderId => Identity;
    public ProviderCapability Capabilities => ProviderCapability.PlaylistRead | ProviderCapability.MediaResolve;
    public IProviderPlaylistReader PlaylistReader => this;
    public bool HasSession => Volatile.Read(ref session) is not null;
    public event Action? SessionExpired;

    public void SetSession(NeteaseSession? value)
    {
        if (value is not null && (!ValidCookie(value.MusicU) || value.Nmtid is not null && !ValidCookie(value.Nmtid) ||
            value.CsrfToken is not null && !ValidCookie(value.CsrfToken)))
            throw new InvalidDataException("网易云登录信息格式无效");
        lock (sessionGate)
        {
            requests.Invalidate();
            Volatile.Write(ref verifiedProfile, null);
            Volatile.Write(ref session, value);
        }
    }

    public async Task<NeteaseCommentPage> CommentsAsync(long id, int page, CancellationToken ct)
    {
        const int limit = 20;
        var rid = $"R_SO_4_{id.ToString(CultureInfo.InvariantCulture)}";
        var response = await SendAsync($"/api/v1/resource/comments/{rid}",
            new { rid, limit, offset = checked((page - 1) * limit), beforeTime = 0, csrf_token = "" }, false, null, ct);
        var data = response.Body;
        var hot = page == 1 ? ReadComments(data, "hotComments") : [];
        if (page == 1 && hot.Length == 0) hot = ReadComments(data, "topComments");
        return new(hot, ReadComments(data, "comments"), (int)Math.Clamp(Number(data, "total"), 0, int.MaxValue),
            Field(data, "more").ValueKind == JsonValueKind.True);
    }

    private static NeteaseComment[] ReadComments(JsonElement data, string key) => Items(data, key).Select(item =>
    {
        var user = Field(item, "user");
        var time = Number(item, "time");
        return new NeteaseComment(Number(item, "commentId"), String(user, "nickname"),
            time is > 0 and <= 253402300799999 ? DateTimeOffset.FromUnixTimeMilliseconds(time) : null,
            String(item, "content"), Image(user, "avatarUrl"), (int)Math.Clamp(Number(item, "likedCount"), 0, int.MaxValue));
    }).Where(comment => !string.IsNullOrWhiteSpace(comment.Body)).ToArray();

    public bool IsCurrentFavoriteLibrary(NeteaseFavoriteLibrary? library) =>
        library is not null && ReferenceEquals(library.Session, Volatile.Read(ref session));

    public bool CanWriteFavorites(NeteaseFavoriteLibrary? library) =>
        IsCurrentFavoriteLibrary(library) && library!.Session.CsrfToken is { Length: > 0 } &&
        Volatile.Read(ref verifiedProfile) is { } profile && ReferenceEquals(profile.Session, library.Session) &&
        profile.Id == library.UserId;

    public async Task<HashSet<long>> LikedTrackIdsAsync(long uid, CancellationToken ct) =>
        (await LoadFavoriteLibraryAsync(uid, ct).ConfigureAwait(false))?.Ids.ToHashSet() ?? [];

    public async Task<NeteaseFavoriteLibrary?> LoadFavoriteLibraryAsync(long uid, CancellationToken ct)
    {
        var current = Volatile.Read(ref session);
        if (current is null) return null;
        var response = await SendAsync("/api/song/like/get", new { uid }, true, current, ct).ConfigureAwait(false);
        if (!ReferenceEquals(current, Volatile.Read(ref session))) return null;
        var ids = Field(response.Body, "ids");
        if (ids.ValueKind != JsonValueKind.Array) throw new InvalidDataException("网易云音乐缺少红心列表");
        var result = new HashSet<long>();
        foreach (var item in ids.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt64(out var id) || id <= 0)
                throw new InvalidDataException("网易云红心列表不完整");
            result.Add(id);
        }
        return new(current, uid, result);
    }

    public async Task<NeteaseFavoriteLibrary> SetLikedTrackAsync(NeteaseFavoriteLibrary library, long id, bool liked, CancellationToken ct)
    {
        if (!CanWriteFavorites(library)) throw new UnauthorizedAccessException("网易云登录已切换或缺少红心授权信息");
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        ct.ThrowIfCancellationRequested();
        await SendAsync("/api/radio/like", new
        {
            alg = "itembased", trackId = id, like = liked, time = "3", csrf_token = library.Session.CsrfToken
        }, false, library.Session, ct, favoriteWrite: true).ConfigureAwait(false);
        async Task<NeteaseFavoriteLibrary> ReadBack()
        {
            ct.ThrowIfCancellationRequested();
            if (!CanWriteFavorites(library)) throw new UnauthorizedAccessException("网易云登录已切换");
            var snapshot = await LoadFavoriteLibraryAsync(library.UserId, ct).ConfigureAwait(false);
            if (!CanWriteFavorites(library) || snapshot is null || !ReferenceEquals(library.Session, snapshot.Session))
                throw new UnauthorizedAccessException("网易云登录已切换");
            return snapshot;
        }
        var confirmed = await ReadBack().ConfigureAwait(false);
        if (confirmed.Ids.Contains(id) != liked)
        {
            await Task.Delay(1200, ct).ConfigureAwait(false);
            confirmed = await ReadBack().ConfigureAwait(false);
            if (confirmed.Ids.Contains(id) != liked)
                throw new InvalidDataException("网易云红心回读未确认");
        }
        return confirmed;
    }

    public Task<NeteaseArtist> ArtistAsync(long id, CancellationToken ct) =>
        requests.Catalog.ReadAsync("artist", id.ToString(CultureInfo.InvariantCulture), 0, ct,
            token => FetchArtistAsync(id, token), value => value with { Songs = [.. value.Songs] },
            value => value.Name.Length > 0 && value.Songs.Length > 0);

    private async Task<NeteaseArtist> FetchArtistAsync(long id, CancellationToken ct)
    {
        var response = await SendAsync(FormattableString.Invariant($"/api/v1/artist/{id}"), new { }, false, null, ct);
        var artist = Field(response.Body, "artist");
        if (Field(artist, "id").ValueKind != JsonValueKind.Undefined && Number(artist, "id") != id)
            throw new InvalidDataException("网易云歌手标识不匹配");
        return new(String(artist, "name"), Tracks(response.Body, "hotSongs").Take(50).ToArray());
    }

    public Task<NeteaseAlbumPage> ArtistAlbumsAsync(long id, int offset, CancellationToken ct) =>
        requests.Catalog.ReadAsync("artist-albums", id.ToString(CultureInfo.InvariantCulture), offset, ct,
            token => FetchArtistAlbumsAsync(id, offset, token), value => value with { Albums = [.. value.Albums] },
            value => value.Albums.Length is > 0 and <= 30);

    private async Task<NeteaseAlbumPage> FetchArtistAlbumsAsync(long id, int offset, CancellationToken ct)
    {
        var response = await SendAsync(FormattableString.Invariant($"/api/artist/albums/{id}"),
            new { limit = 30, offset, total = true }, false, null, ct);
        return new(Items(response.Body, "hotAlbums").Select(ReadAlbum).Where(album => album.Id > 0).ToArray(),
            Field(response.Body, "more").ValueKind == JsonValueKind.True);
    }

    public Task<NeteaseAlbumDetail> AlbumAsync(long id, CancellationToken ct) =>
        requests.Catalog.ReadAsync("album", id.ToString(CultureInfo.InvariantCulture), 0, ct,
            token => FetchAlbumAsync(id, token), value => value with { Songs = [.. value.Songs] },
            value => value.Songs.Length is > 0 and <= 300);

    private async Task<NeteaseAlbumDetail> FetchAlbumAsync(long id, CancellationToken ct)
    {
        var response = await SendAsync(FormattableString.Invariant($"/api/v1/album/{id}"), new { }, false, null, ct);
        var album = ReadAlbum(Field(response.Body, "album"));
        if (album.Id != id) throw new InvalidDataException("网易云没有返回该专辑");
        return new(album, Tracks(response.Body, "songs"));
    }

    private static NeteaseAlbum ReadAlbum(JsonElement row)
    {
        var published = Number(row, "publishTime");
        return new(Number(row, "id"), String(row, "name"), Image(row, "picUrl"),
            published is > 0 and <= 253402300799999 ? DateTimeOffset.FromUnixTimeMilliseconds(published) : null);
    }

    public async Task<NeteaseTrack[]> SearchAsync(string query, CancellationToken ct)
    {
        var response = await SendAsync("/api/search/get",
            new { s = query, type = 1, offset = 0, limit = 30, csrf_token = "" }, false, null, ct);
        return Tracks(Field(response.Body, "result"), "songs");
    }

    public async Task<(string Original, string Translation)> LyricsAsync(long id, CancellationToken ct)
    {
        var response = await SendAsync("/api/song/lyric", new { id, tv = -1, lv = -1, rv = -1, kv = -1, _nmclfl = 1 },
            true, null, ct);
        return (String(Field(response.Body, "lrc"), "lyric"), String(Field(response.Body, "tlyric"), "lyric"));
    }

    public async Task<string> CreateQrAsync(CancellationToken ct)
    {
        var response = await SendAsync("/api/login/qrcode/unikey", new { type = 3 }, true, null, ct);
        var key = String(response.Body, "unikey");
        if (key.Length is < 8 or > 100) throw new InvalidDataException("暂时无法生成登录二维码");
        return key;
    }

    public async Task<NeteaseQrResult> PollQrAsync(string key, CancellationToken ct)
    {
        var response = await SendAsync("/api/login/qrcode/client/login", new { key, type = 3 }, true, null, ct, qr: true);
        return new((int)Number(response.Body, "code"), response.Session);
    }

    public async Task<NeteasePlaylist[]> PlaylistsAsync(CancellationToken ct)
    {
        var current = Volatile.Read(ref session) ?? throw new InvalidOperationException("请先登录网易云音乐");
        var uid = (await ReadProfileAsync(current, ct)).Id;
        var lists = new List<NeteasePlaylist>();
        for (var offset = 0; offset < 3000; offset += 30)
        {
            var response = await SendAsync("/api/user/playlist", new { uid, limit = 30, offset, includeVideo = true }, false, current, ct);
            var rows = Items(response.Body, "playlist");
            lists.AddRange(rows.Select(row => new NeteasePlaylist(Number(row, "id"), String(row, "name"), Image(row, "coverImgUrl")))
                .Where(row => row.Id > 0));
            if (rows.Length == 0 || Field(response.Body, "more").ValueKind != JsonValueKind.True) break;
        }
        return lists.ToArray();
    }

    public Task<NeteaseProfile> ProfileAsync(CancellationToken ct) =>
        ReadProfileAsync(Volatile.Read(ref session) ?? throw new InvalidOperationException("请先登录网易云音乐"), ct);

    private async Task<NeteaseProfile> ReadProfileAsync(NeteaseSession current, CancellationToken ct)
    {
        var response = await SendAsync("/api/w/nuser/account/get", new { }, false, current, ct);
        var id = Number(Field(response.Body, "account"), "id");
        if (id <= 0)
        {
            Expire(current);
            throw new UnauthorizedAccessException("网易云登录已失效");
        }
        var profile = Field(response.Body, "profile");
        lock (sessionGate)
        {
            if (!ReferenceEquals(current, session)) throw new UnauthorizedAccessException("网易云登录已切换");
            Volatile.Write(ref verifiedProfile, new VerifiedProfile(current, id));
        }
        return new(id, String(profile, "nickname"), Image(profile, "avatarUrl"));
    }

    // Public catalog requests use the pinned R32-b reference module payloads.
    public async Task<NeteasePlaylist[]> RecommendationsAsync(CancellationToken ct)
    {
        var response = await SendAsync("/api/personalized/playlist", new { limit = 30, total = true, n = 1000 }, false, null, ct);
        return PublicLists(response.Body, "result", "picUrl");
    }

    public async Task<NeteasePlaylist[]> RankingsAsync(CancellationToken ct)
    {
        var response = await SendAsync("/api/toplist", new { }, false, null, ct);
        return PublicLists(response.Body, "list", "coverImgUrl");
    }

    private static NeteasePlaylist[] PublicLists(JsonElement body, string listName, string imageName) =>
        Items(body, listName).Select(row => new NeteasePlaylist(Number(row, "id"), String(row, "name"), Image(row, imageName)))
            .Where(row => row.Id > 0 && row.Name.Length > 0).ToArray();

    private const int PlaylistPageSize = 150;

    public PlaylistPager<NeteaseTrack> OpenPlaylist(long id, bool requireSession = true)
    {
        long[]? ids = null;
        lock (sessionGate)
        {
            var current = requireSession
                ? session ?? throw new InvalidOperationException("请先登录网易云音乐")
                : null;
            var reads = requests.Catalog;
            var key = id.ToString(CultureInfo.InvariantCulture);
            var scope = requireSession ? "account" : "public";
            return new(requests.Capture(), async (offset, ct) =>
            {
                ids ??= await reads.ReadAsync(scope + "-index", key, 0, ct,
                    token => PlaylistIdsAsync(id, current, token), value => value); // private read-only index
                ct.ThrowIfCancellationRequested();
                if (offset == ids.Length) return new([], offset, false);
                var end = Math.Min(offset + PlaylistPageSize, ids.Length);
                var batch = ids[offset..end];
                // Membership may change between two opens. Only join identical ordered slices.
                var rows = await reads.ReadAsync(scope + "-tracks", key + "/" + string.Join(",", batch), offset, ct,
                    token => PlaylistBatchAsync(batch, current, token), value => value.ToArray());
                return new(rows, end, end < ids.Length);
            });
        }
    }

    private async Task<long[]> PlaylistIdsAsync(long id, NeteaseSession? current, CancellationToken ct)
    {
        var response = await SendAsync("/api/v6/playlist/detail", new { id, n = 100000, s = 8 }, true, current, ct);
        var list = Field(response.Body, "playlist");
        if (Field(list, "trackIds").ValueKind != JsonValueKind.Array ||
            (Field(list, "id").ValueKind != JsonValueKind.Undefined && Number(list, "id") != id))
            throw new InvalidDataException("歌单索引无效");
        return Items(list, "trackIds").Select(row => Number(row, "id")).Where(trackId => trackId > 0).ToArray();
    }

    private async Task<NeteaseTrack[]> PlaylistBatchAsync(long[] batch, NeteaseSession? current, CancellationToken ct)
    {
        var c = NeteaseProtocol.Serialize(batch.Select(trackId => new { id = trackId }));
        var detail = await SendAsync("/api/v3/song/detail", new { c }, true, current, ct);
        if (Field(detail.Body, "songs").ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("歌单歌曲响应无效");
        var byId = Tracks(detail.Body, "songs").DistinctBy(track => track.Id).ToDictionary(track => track.Id);
        return batch.Where(byId.ContainsKey).Select(id => byId[id]).ToArray();
    }

    public async Task<NeteaseTrack[]> PlaylistTracksAsync(long id, CancellationToken ct, bool requireSession = true,
        Func<NeteaseTrack[], Task>? onBatch = null)
    {
        var current = requireSession
            ? Volatile.Read(ref session) ?? throw new InvalidOperationException("请先登录网易云音乐")
            : null;
        var batches = (await PlaylistIdsAsync(id, current, ct)).Chunk(PlaylistPageSize);
        var tracks = new List<NeteaseTrack>();
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Run up to five requests together, publishing ordered results as soon as each prior batch is ready.
        foreach (var window in batches.Chunk(5))
        {
            var tasks = window.Select(batch => PlaylistBatchAsync(batch, current, pending.Token)).ToArray();
            try
            {
                foreach (var task in tasks)
                {
                    var rows = await task;
                    ct.ThrowIfCancellationRequested();
                    tracks.AddRange(rows);
                    if (onBatch is not null) await onBatch(rows);
                }
            }
            catch
            {
                pending.Cancel();
                try { await Task.WhenAll(tasks); }
                catch { /* Observe sibling failures while preserving the original error. */ }
                throw;
            }
        }
        return tracks.ToArray();
    }

    async Task<IReadOnlyList<ProviderPlaylist>> IProviderPlaylistReader.ReadAsync(string accountAlias, CancellationToken ct)
    {
        var result = new List<ProviderPlaylist>();
        foreach (var list in await PlaylistsAsync(ct))
        {
            var songs = await PlaylistTracksAsync(list.Id, ct);
            result.Add(new(Identity, list.Id.ToString(CultureInfo.InvariantCulture), list.Name,
                songs.Select(song => new ProviderTrackRef(Identity, song.Id.ToString(CultureInfo.InvariantCulture),
                    song.Title, song.Artist, song.Album) { CoverUrl = song.Cover }).ToArray()) { CoverUrl = list.Cover });
        }
        return result;
    }

    public async Task<NeteaseMedia?> ResolveAsync(long id, string quality, CancellationToken ct)
    {
        foreach (var level in PlaybackLevels(quality))
        {
            var (source, _) = await ResolveLevelAsync(id, level, ct);
            if (source is not null) return source;
        }
        return null;
    }

    private static string[] PlaybackLevels(string quality) =>
        quality == "standard" ? ["standard"] : ["exhigh", "standard"];

    private async Task<(NeteaseMedia? Source, string Unavailable)> ResolveLevelAsync(long id, string level, CancellationToken ct)
    {
        var current = Volatile.Read(ref session);
        var payload = new { ids = $"[{id.ToString(CultureInfo.InvariantCulture)}]", level, encodeType = "aac", e_r = false };
        var response = await SendAsync("/api/song/enhance/player/url/v1", payload, true, current, ct, guestFallback: true);
        var song = Items(response.Body, "data").FirstOrDefault(row => Number(row, "id") == id);
        var fee = (int)Number(song, "fee");
        if (!Uri.TryCreate(String(song, "url"), UriKind.Absolute, out var address) || !AllowedMedia(address))
        {
            var reason = Number(song, "code") == 451 || Field(song, "noCopyrightRcmd").ValueKind == JsonValueKind.Object
                ? "版权限制，暂无法播放"
                : fee switch { 1 => "VIP 专享歌曲，需要会员权限", 4 => "付费歌曲，需要购买后播放", _ => "这首歌暂无可用音源" };
            return (null, reason);
        }
        var preview = Field(song, "freeTrialInfo");
        return (new(address, fee,
            preview.ValueKind == JsonValueKind.Object ? (int)Number(preview, "start") : null,
            preview.ValueKind == JsonValueKind.Object ? (int)Number(preview, "end") : null), "");
    }

    public async Task<(NeteaseMedia Source, MemoryStream Stream, string Level)> OpenPlaybackAsync(long id, string quality,
        CancellationToken ct)
    {
        var reason = "这首歌暂无可用音源";
        foreach (var level in PlaybackLevels(quality))
        {
            try
            {
                var (source, unavailable) = await ResolveLevelAsync(id, level, ct);
                if (source is not null)
                    return (source, await OpenMediaAsync(source, ct), level);
                reason = unavailable;
            }
            catch (Exception error) when (!ct.IsCancellationRequested &&
                error is HttpRequestException or OperationCanceledException or IOException or InvalidDataException)
            {
                reason = "网易云音源暂时无法加载，请稍后重试";
            }
        }
        ct.ThrowIfCancellationRequested();
        throw new NeteasePlaybackException(reason);
    }

    public async Task<MemoryStream> OpenDownloadAsync(long id, string quality, Action<int> progress, CancellationToken ct)
    {
        bool previewFound = false;
        foreach (var level in PlaybackLevels(quality))
        {
            try
            {
                var (source, _) = await ResolveLevelAsync(id, level, ct);
                if (source is null) continue;
                if (source.PreviewStart.HasValue || source.PreviewEnd.HasValue)
                {
                    previewFound = true;
                    continue;
                }
                return await OpenResourceAsync(source.Address, 128 * 1024 * 1024, false, ct, progress).ConfigureAwait(false);
            }
            catch (Exception error) when (!ct.IsCancellationRequested &&
                error is HttpRequestException or OperationCanceledException or IOException or InvalidDataException or System.Text.Json.JsonException) { }
        }
        ct.ThrowIfCancellationRequested();
        if (previewFound) throw new NeteasePreviewDownloadException();
        throw new NeteasePlaybackException("暂时无法下载这首歌");
    }

    public async Task<MemoryStream> OpenMediaAsync(NeteaseMedia source, CancellationToken ct)
        => await OpenResourceAsync(source.Address, 128 * 1024 * 1024, false, ct).ConfigureAwait(false);

    public CancellationToken ArtworkLifetime => requests.Capture();

    public async Task<MemoryStream> OpenArtworkAsync(string address, CancellationToken ct)
        => await OpenResourceAsync(new Uri(address), 4 * 1024 * 1024, true, ct).ConfigureAwait(false);

    private async Task<MemoryStream> OpenResourceAsync(Uri url, int limit, bool image, CancellationToken ct,
        Action<int>? downloadProgress = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        for (var redirect = 0; redirect <= 4; redirect++)
        {
            if (!AllowedMedia(url) || image && url.Scheme != "https")
                throw new InvalidDataException("不支持该资源地址");
            using var response = await media.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
            {
                url = new Uri(url, next);
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (image && response.Content.Headers.ContentType?.MediaType is not ("image/jpeg" or "image/jpg" or "image/png" or "image/webp"))
                throw new InvalidDataException("不支持该封面格式");
            if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("资源大小超出限制");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var result = new MemoryStream();
            try
            {
                var buffer = new byte[64 * 1024];
                int count;
                int reported = 0;
                var contentLength = response.Content.Headers.ContentLength;
                while ((count = await stream.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    if (result.Length + count > limit) throw new InvalidDataException("音源大小超出限制");
                    result.Write(buffer, 0, count);
                    if (downloadProgress != null && contentLength is > 0)
                    {
                        var percent = (int)Math.Min(90, result.Length * 90 / contentLength.Value);
                        if (percent >= reported + 5)
                        {
                            downloadProgress(percent);
                            reported = percent;
                        }
                    }
                }
                if (result.Length == 0) throw new InvalidDataException("音源没有返回音频");
                result.Position = 0;
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }
        throw new InvalidDataException("音源跳转过多");
    }

    private async Task<(JsonElement Body, NeteaseSession? Session)> SendAsync<T>(
        string path, T payload, bool encrypted, NeteaseSession? credentials, CancellationToken ct,
        bool qr = false, bool guestFallback = false, bool favoriteWrite = false)
    {
        CancellationToken lifetime;
        lock (sessionGate)
        {
            if (credentials != null && !ReferenceEquals(credentials, session))
                throw new UnauthorizedAccessException("网易云登录已切换");
            lifetime = requests.Capture();
        }
        var baseUri = encrypted ? Desktop : Web;
        using var request = new HttpRequestMessage(HttpMethod.Post,
            new Uri(baseUri, (encrypted ? "/eapi/" : "/weapi/") + path[5..]));
        request.Headers.TryAddWithoutValidation("User-Agent", DesktopAgent);
        request.Headers.Referrer = Web;
        var cookies = new Dictionary<string, string>();
        // Keep the desktop context from QR login and library reads on the WEAPI write.
        if (favoriteWrite)
        {
            if (encrypted || path != "/api/radio/like" || credentials?.CsrfToken is not { Length: > 0 } ||
                !ReferenceEquals(credentials, Volatile.Read(ref session)))
                throw new UnauthorizedAccessException("网易云红心会话无效");
            request.Headers.Add("Origin", Web.GetLeftPart(UriPartial.Authority));
        }
        if (encrypted || favoriteWrite)
        {
            cookies["os"] = "pc";
            cookies["appver"] = "3.1.17.204416";
        }
        if (encrypted)
        {
            cookies["osver"] = "10.0.19045";
            cookies["deviceId"] = deviceId;
            cookies["channel"] = "netease";
            cookies["requestId"] = $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}_{RandomNumberGenerator.GetInt32(10000):D4}";
        }
        if (credentials is not null)
        {
            cookies["MUSIC_U"] = credentials.MusicU;
            if (credentials.Nmtid is not null) cookies["NMTID"] = credentials.Nmtid;
            if (favoriteWrite && credentials.CsrfToken is not null) cookies["__csrf"] = credentials.CsrfToken;
        }
        if (cookies.Count > 0)
            request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies.Select(pair => $"{pair.Key}={pair.Value}")));
        if (encrypted)
        {
            var body = JsonSerializer.SerializeToElement(payload).EnumerateObject()
                .ToDictionary(property => property.Name, property => (object)property.Value);
            body["header"] = cookies;
            request.Content = new FormUrlEncodedContent([new("params", NeteaseProtocol.Eapi(path, body))]);
        }
        else
        {
            var form = NeteaseProtocol.Weapi(payload);
            request.Content = new FormUrlEncodedContent([new("params", form.Params), new("encSecKey", form.EncSecKey)]);
        }
        using var response = await SessionRequests.RunAsync(lifetime, ct,
            token => api.SendAsync(request, token)).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var responseBytes = await response.Content.ReadAsByteArrayAsync(ct);
        using var json = JsonDocument.Parse(encrypted ? NeteaseProtocol.DecodeEapiResponse(responseBytes) : responseBytes);
        SessionRequests.Demand(lifetime);
        var bodyResult = json.RootElement.Clone();
        var code = Number(bodyResult, "code");
        if (credentials is not null && code is 301 or 401)
        {
            Expire(credentials);
            if (guestFallback) return await SendAsync(path, payload, encrypted, null, ct);
        }
        if (favoriteWrite && code != 200) throw new NeteaseLikeRejectedException(code);
        if (!qr && code != 200) throw new InvalidDataException($"网易云音乐请求失败（{code}）");
        return (bodyResult, qr && code == 803 ? ParseSession(response, baseUri) : null);
    }

    private void Expire(NeteaseSession credentials)
    {
        lock (sessionGate)
        {
            if (!ReferenceEquals(session, credentials)) return;
            SetSession(null);
        }
        SessionExpired?.Invoke();
    }

    private static NeteaseSession? ParseSession(HttpResponseMessage response, Uri host)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var values)) return null;
        var jar = new CookieContainer();
        foreach (var value in values)
        {
            try { jar.SetCookies(host, value); }
            catch (CookieException) { }
        }
        var cookies = jar.GetCookies(host);
        var token = cookies["MUSIC_U"]?.Value;
        var csrf = cookies["__csrf"]?.Value;
        return token is not null && ValidCookie(token)
            ? new(token, cookies["NMTID"]?.Value) { CsrfToken = csrf is not null && ValidCookie(csrf) ? csrf : null }
            : null;
    }

    private static bool ValidCookie(string value) => value.Length is > 0 and <= 4096 &&
        value.All(c => c is >= '!' and <= '~' && c is not ';' and not ',' and not '"' and not '\\');
    private static bool AllowedMedia(Uri url) => url.IsDefaultPort && url.UserInfo.Length == 0 &&
        url.Scheme is "https" or "http" && (url.Host.EndsWith(".music.126.net", StringComparison.OrdinalIgnoreCase)
            || url.Host.EndsWith(".music.163.com", StringComparison.OrdinalIgnoreCase)
            || url.Host.EndsWith(".126.net", StringComparison.OrdinalIgnoreCase));

    private static HttpClient CreateClient() => new(new SocketsHttpHandler
    {
        UseCookies = false, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All
    }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 8 * 1024 * 1024 };

    private static NeteaseTrack[] Tracks(JsonElement source, string key) => Items(source, key).Select(row =>
    {
        var album = Field(row, "al");
        if (album.ValueKind != JsonValueKind.Object) album = Field(row, "album");
        var artists = Items(row, "ar");
        if (artists.Length == 0) artists = Items(row, "artists");
        var milliseconds = Number(row, "dt");
        if (milliseconds == 0) milliseconds = Number(row, "duration");
        return new NeteaseTrack(Number(row, "id"), String(row, "name"),
            string.Join("、", artists.Select(artist => String(artist, "name")).Where(name => name.Length > 0)),
            String(album, "name"), (int)Math.Clamp(milliseconds / 1000, 0, int.MaxValue), Image(album, "picUrl"))
        {
            ArtistId = artists.Select(artist => Number(artist, "id")).FirstOrDefault(id => id > 0),
            AlbumId = Number(album, "id")
        };
    }).Where(row => row.Id > 0 && row.Title.Length > 0).ToArray();

    private static JsonElement Field(JsonElement row, string key) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var value) ? value : default;
    private static string String(JsonElement row, string key) => Field(row, key) is
        { ValueKind: JsonValueKind.String } value ? value.GetString() ?? "" : "";
    private static long Number(JsonElement row, string key) => Field(row, key) is
        { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var result) ? result : 0;
    private static JsonElement[] Items(JsonElement row, string key) =>
        Field(row, key) is { ValueKind: JsonValueKind.Array } value ? value.EnumerateArray().ToArray() : [];
    private static string? Image(JsonElement row, string key) =>
        Uri.TryCreate(String(row, key), UriKind.Absolute, out var url) && AllowedMedia(url)
            ? new UriBuilder(url) { Scheme = "https", Port = -1 }.Uri.AbsoluteUri : null;

    public void Dispose()
    {
        SetSession(null);
        api.Dispose();
        media.Dispose();
    }
}
