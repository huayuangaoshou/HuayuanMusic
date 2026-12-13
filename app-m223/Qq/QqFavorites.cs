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

    public async Task<QqFavoriteLibrary?> LoadFavoriteLibraryAsync(CancellationToken ct)
    {
        var session = Session;
        if (session is null) return null;
        var own = await ReadOwnPlaylistsAsync(session, ct).ConfigureAwait(false);
        // A user-created playlist may have exactly the same display name.
        var system = own.Where(item => item.Id > 0 && item.DirectoryId == 201).ToArray();
        if (system.Length != 1) return null;
        var list = system[0];
        if (list.Songs > MaxFavoriteTracks) throw new InvalidDataException("QQ 喜欢列表超过安全读取上限");

        var mids = new HashSet<string>(StringComparer.Ordinal);
        for (int offset = 0; offset < MaxFavoriteTracks && ReferenceEquals(Session, session);)
        {
            var page = await ReadPlaylistTracksAsync(list.Id, offset, CollectionPageSize, ct, session).ConfigureAwait(false);
            if (page.NextOffset - offset != page.Tracks.Length)
                throw new InvalidDataException("QQ 喜欢列表包含缺少标识的歌曲");
            foreach (var track in page.Tracks)
                if (!ValidMid(track.Mid) || !mids.Add(track.Mid))
                    throw new InvalidDataException("QQ 红心列表存在无效或重复标识");
            offset = page.NextOffset;
            if (!page.HasMore && offset >= list.Songs)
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

        async Task<bool> ReadState(QqFavoriteFailure stage)
        {
            var data = await Read(QqProtocol.FavoriteState(library.Session.MusicId, track.Mid), stage).ConfigureAwait(false);
            return Property(Property(data, "m_fan"), track.Mid).ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw new QqFavoriteWriteRejectedException(stage)
            };
        }

        Guard();
        if (track.SongId <= 0 || !ValidMid(track.Mid)) throw new ArgumentException("QQ 歌曲标识无效", nameof(track));
        var detail = await Read(QqProtocol.FavoriteIdentity(library.Session.MusicId, track.Mid), QqFavoriteFailure.Identity).ConfigureAwait(false);
        var canonical = Property(detail, "track_info");
        if (Id(canonical, "id") != track.SongId || Text(canonical, "mid") != track.Mid)
            throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.Identity);

        if (await ReadState(QqFavoriteFailure.Status).ConfigureAwait(false) != liked)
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

            if (await ReadState(QqFavoriteFailure.Confirmation).ConfigureAwait(false) != liked)
            {
                await Task.Delay(1200, ct).ConfigureAwait(false);
                if (await ReadState(QqFavoriteFailure.Confirmation).ConfigureAwait(false) != liked)
                    throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.NotReflected, 0);
            }
        }

        Guard();
        var confirmed = new HashSet<string>(library.Tracks, StringComparer.Ordinal);
        if (liked) confirmed.Add(track.Mid); else confirmed.Remove(track.Mid);
        return new QqFavoriteLibrary(library.Session, library.Playlist, confirmed);
    }
}
