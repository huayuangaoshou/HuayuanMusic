using System.Text.Json;

namespace HuayuanMusic.Provider.Qq;

public enum QqFavoriteFailure { Gateway, Module, InvalidReply, Business, LibraryChanged, NotReflected, Identity, Status, Confirmation, ReadOnly }

public sealed class QqFavoriteWriteRejectedException(QqFavoriteFailure stage, long? code = null)
    : QqPlaybackException("QQ 音乐未确认红心写入")
{
    public QqFavoriteFailure Stage { get; } = stage;
    public long? Code { get; } = code;
    // A rejected module may still include a business result. Never retain the response body.
    public int? NestedResultCode { get; internal init; }
}

public sealed class QqPlaylistIndex
{
    internal QqPlaylistIndex(QqSession session, QqAccountPlaylist[] playlists, QqAccountPlaylist? liked)
    {
        Session = session;
        Playlists = playlists;
        Liked = liked;
    }

    internal QqSession Session { get; }
    internal QqAccountPlaylist? Liked { get; }
    public QqAccountPlaylist[] Playlists { get; }
}

public sealed class QqFavoriteLibrary
{
    internal QqFavoriteLibrary(QqSession session, QqAccountPlaylist playlist, HashSet<string> tracks)
    {
        Session = session;
        Playlist = playlist;
        Tracks = tracks;
    }

    internal QqSession Session { get; }
    public QqAccountPlaylist Playlist { get; }
    public IReadOnlySet<string> Tracks { get; }
}

public sealed partial class QqProvider
{
    private const int MaxFavoriteTracks = 20_000;
    private readonly SemaphoreSlim favoriteWriter = new(1, 1);
    private long? favoriteWriteRefusal;
    public long? FavoriteWriteRefusal { get { lock (vipGate) return favoriteWriteRefusal; } }

    // Account-page display only. Mutations always request a new index before and after.
    public Task<QqFavoriteLibrary?> LoadFavoriteLibraryAsync(QqPlaylistIndex index, CancellationToken ct) =>
        ReadFavoriteLibraryAsync(index.Session, ct, index: index);

    public bool IsCurrentFavoriteLibrary(QqFavoriteLibrary? library) =>
        library is not null && ReferenceEquals(Session, library.Session);

    public Task<QqFavoriteLibrary?> LoadFavoriteLibraryAsync(CancellationToken ct) =>
        ReadFavoriteLibraryAsync(Session, ct);

    public static Uri? OfficialSongLink(QqTrack track) =>
        track.SongId > 0 && !string.IsNullOrEmpty(track.Mid) && ValidMid(track.Mid)
            ? new Uri("https://i2.y.qq.com/a/song/" + track.Mid) : null;

    public async Task<QqFavoriteLibrary> RecheckFavoriteAsync(QqFavoriteLibrary prior, QqTrack track, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsCurrentFavoriteLibrary(prior)) throw new UnauthorizedAccessException("QQ 登录已切换");
        if (OfficialSongLink(track) is null) throw new InvalidDataException("QQ 歌曲标识无效");
        var fresh = await ReadFavoriteLibraryAsync(prior.Session, ct, prior.Playlist.Id, track).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!IsCurrentFavoriteLibrary(prior)) throw new UnauthorizedAccessException("QQ 登录已切换");
        return fresh ?? throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.LibraryChanged);
    }

    private async Task<QqFavoriteLibrary?> ReadFavoriteLibraryAsync(QqSession? session, CancellationToken ct,
        long? expectedId = null, QqTrack? target = null, QqPlaylistIndex? index = null)
    {
        if (session is null || !ReferenceEquals(Session, session)) return null;
        index ??= await ReadPlaylistIndexAsync(session, ct).ConfigureAwait(false);
        if (index.Liked is not { } list) return null;
        if (expectedId.HasValue && list.Id != expectedId) return null;
        if (list.Songs < 0) throw new InvalidDataException("QQ 喜欢列表缺少数量");
        if (list.Songs > MaxFavoriteTracks) throw new InvalidDataException("QQ 喜欢列表超过安全读取上限");

        var mids = new HashSet<string>(StringComparer.Ordinal);
        for (int offset = 0; offset < MaxFavoriteTracks && ReferenceEquals(Session, session);)
        {
            RequirePlaylistSession(session);
            var page = await ReadPlaylistTracksAsync(list.Id, offset, PlaylistPageSize, ct, session, list.Songs).ConfigureAwait(false);
            if (page.NextOffset - offset != page.Tracks.Length)
                throw new InvalidDataException("QQ 喜欢列表包含缺少标识的歌曲");
            foreach (var track in page.Tracks)
            {
                if (target != null && (track.Mid == target.Mid) != (track.SongId == target.SongId))
                    throw new InvalidDataException("QQ 歌曲标识不一致");
                if (!ValidMid(track.Mid) || !mids.Add(track.Mid))
                    throw new InvalidDataException("QQ 红心列表存在无效或重复标识");
            }
            offset = page.NextOffset;
            if (offset > list.Songs || (!page.HasMore && offset != list.Songs))
                throw new InvalidDataException("QQ 喜欢列表数量不一致");
            if (!page.HasMore)
                return ReferenceEquals(Session, session) ? new QqFavoriteLibrary(session, list, mids) : null;
            if (page.Tracks.Length == 0) break;
        }
        if (!ReferenceEquals(Session, session)) return null;
        throw new InvalidDataException("QQ 喜欢列表未完整读取");
    }

    private static void CheckGateway(JsonElement root)
    {
        if (Property(root, "code").ValueKind == JsonValueKind.Undefined) return;
        var code = Id(root, "code", long.MinValue);
        if (code == long.MinValue) throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.InvalidReply);
        if (code != 0) throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.Gateway, code);
    }

    public async Task<QqFavoriteLibrary> SetLikedAsync(QqFavoriteLibrary library, QqTrack track, bool liked, CancellationToken ct)
    {
        await favoriteWriter.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await WriteAndConfirmAsync(library, track, liked, ct).ConfigureAwait(false);
        }
        catch (QqFavoriteWriteRejectedException ex) when (
            ex.Stage is QqFavoriteFailure.Module or QqFavoriteFailure.Business &&
            ex.Code is 1000 or 1001 or 3001)
        {
            lock (vipGate)
                if (ReferenceEquals(Session, library.Session)) favoriteWriteRefusal = ex.Code;
            throw;
        }
        finally { favoriteWriter.Release(); }
    }

    private async Task<QqFavoriteLibrary> WriteAndConfirmAsync(QqFavoriteLibrary library, QqTrack track, bool liked, CancellationToken ct)
    {
        void Guard()
        {
            ct.ThrowIfCancellationRequested();
            if (!IsCurrentFavoriteLibrary(library)) throw new UnauthorizedAccessException("QQ 登录已切换");
            if (FavoriteWriteRefusal is long code)
                throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.ReadOnly, code);
            RequirePlaylistSession(library.Session);
            if (library.Playlist.DirectoryId != 201 || library.Playlist.Id <= 0)
                throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.LibraryChanged);
        }

        async Task<JsonElement> Read(object payload, QqFavoriteFailure stage)
        {
            Guard();
            using var doc = await PostAsync(payload, ct, library.Session).ConfigureAwait(false);
            Guard();
            CheckGateway(doc.RootElement);
            var reply = Property(doc.RootElement, "req_0");
            var code = Id(reply, "code", long.MinValue);
            if (code != 0)
                throw new QqFavoriteWriteRejectedException(stage, code == long.MinValue ? null : code);
            return Property(reply, "data").ValueKind == JsonValueKind.Object
                ? Property(reply, "data").Clone() : throw new QqFavoriteWriteRejectedException(stage);
        }

        // Web sessions use the same authoritative system playlist as the workspace.
        // A rejected, partial or stale read never authorizes a mutation.
        async Task<QqFavoriteLibrary> ReadState(QqFavoriteFailure stage)
        {
            Guard();
            QqFavoriteLibrary? snapshot;
            try
            {
                snapshot = await ReadFavoriteLibraryAsync(library.Session, ct, library.Playlist.Id, track)
                    .ConfigureAwait(false);
            }
            catch (Exception error) when (error is InvalidDataException or JsonException or HttpRequestException or QqPlaybackException)
            {
                throw new QqFavoriteWriteRejectedException(stage, (error as QqFavoriteWriteRejectedException)?.Code);
            }
            Guard();
            return snapshot ?? throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.LibraryChanged);
        }

        Guard();
        if (track.SongId <= 0 || !ValidMid(track.Mid)) throw new ArgumentException("QQ 歌曲标识无效", nameof(track));
        var detail = await Read(QqProtocol.FavoriteIdentity(library.Session.MusicId, track.Mid), QqFavoriteFailure.Identity).ConfigureAwait(false);
        var canonical = Property(detail, "track_info");
        if (Id(canonical, "id") != track.SongId || Text(canonical, "mid") != track.Mid)
            throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.Identity);

        var snapshot = await ReadState(QqFavoriteFailure.Status).ConfigureAwait(false);
        if (snapshot.Tracks.Contains(track.Mid) != liked)
        {
            Guard();
            using var response = await PostAsync(QqProtocol.SetLiked(library.Session.MusicId, track.SongId, liked), ct,
                library.Session, signBody: true).ConfigureAwait(false);
            Guard();
            CheckGateway(response.RootElement);
            var reply = Property(response.RootElement, "req_0");
            var module = Id(reply, "code", long.MinValue);
            if (module == long.MinValue) throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.InvalidReply);
            var data = Property(reply, "data");
            var result = Id(data, "retCode", long.MinValue);
            if (module != 0)
                throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.Module, module)
                {
                    NestedResultCode = result is >= int.MinValue and <= int.MaxValue ? (int)result : null
                };
            if (result == long.MinValue) throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.InvalidReply);
            if (result != 0) throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.Business, result);
            var receipt = Property(data, "result");
            var directory = Id(receipt, "dirId", -1);
            var playlist = Id(receipt, "tid", -1);
            // A neutral receipt is not proof of success. Only the following cloud read is.
            if (!(directory == 201 && playlist == library.Playlist.Id) && !(directory == 0 && playlist == 0))
                throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.LibraryChanged);

            snapshot = await ReadState(QqFavoriteFailure.Confirmation).ConfigureAwait(false);
            if (snapshot.Tracks.Contains(track.Mid) != liked)
            {
                await Task.Delay(1200, ct).ConfigureAwait(false);
                snapshot = await ReadState(QqFavoriteFailure.Confirmation).ConfigureAwait(false);
                if (snapshot.Tracks.Contains(track.Mid) != liked)
                    throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.NotReflected, 0);
            }
        }

        Guard();
        return snapshot;
    }
}
