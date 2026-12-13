using System.Text.Json;

namespace HuayuanMusic.Provider.Qq;

public enum QqFavoriteFailure { Gateway, Module, InvalidReply, Business, LibraryChanged, NotReflected, Identity, Status, Confirmation }

public sealed class QqFavoriteWriteRejectedException(QqFavoriteFailure stage, long? code = null)
    : QqPlaybackException("QQ 音乐未确认红心写入")
{
    public QqFavoriteFailure Stage { get; } = stage;
    public long? Code { get; } = code;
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

    public bool IsCurrentFavoriteLibrary(QqFavoriteLibrary? library) =>
        library is not null && ReferenceEquals(Session, library.Session);

    public Task<QqFavoriteLibrary?> LoadFavoriteLibraryAsync(CancellationToken ct) =>
        ReadFavoriteLibraryAsync(Session, ct);

    private async Task<QqFavoriteLibrary?> ReadFavoriteLibraryAsync(QqSession? session, CancellationToken ct,
        long? expectedId = null, QqTrack? target = null)
    {
        if (session is null || !ReferenceEquals(Session, session)) return null;
        var own = await ReadOwnPlaylistsAsync(session, ct, favorites: true).ConfigureAwait(false);
        // A user-created playlist may have exactly the same display name.
        var system = own.Where(item => item.Id > 0 && item.DirectoryId == 201).ToArray();
        if (system.Length != 1) return null;
        var list = system[0];
        if (expectedId.HasValue && list.Id != expectedId) return null;
        if (list.Songs < 0) throw new InvalidDataException("QQ 喜欢列表缺少数量");
        if (list.Songs > MaxFavoriteTracks) throw new InvalidDataException("QQ 喜欢列表超过安全读取上限");

        var mids = new HashSet<string>(StringComparer.Ordinal);
        for (int offset = 0; offset < MaxFavoriteTracks && ReferenceEquals(Session, session);)
        {
            var page = await ReadPlaylistTracksAsync(list.Id, offset, CollectionPageSize, ct, session).ConfigureAwait(false);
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
        void Guard()
        {
            ct.ThrowIfCancellationRequested();
            if (!IsCurrentFavoriteLibrary(library)) throw new UnauthorizedAccessException("QQ 登录已切换");
            var session = library.Session;
            if (string.IsNullOrEmpty(session.MusicId) || !session.MusicId.All(char.IsAsciiDigit) ||
                session.MusicId.All(c => c == '0') ||
                (session.ExpiresAt > 0 && session.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                throw new UnauthorizedAccessException("QQ 会话无效或已过期");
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
            if (module != 0) throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.Module, module);
            var data = Property(reply, "data");
            var result = Id(data, "retCode", long.MinValue);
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
