using System.Text.Json;

namespace HuayuanMusic.Provider.Qq;

public enum QqFavoriteFailure { Gateway, Module, InvalidReply, Business, LibraryChanged, NotReflected }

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

    public async Task<QqFavoriteLibrary> SetLikedAsync(QqFavoriteLibrary library, QqTrack track, bool liked, CancellationToken ct)
    {
        if (!IsCurrentFavoriteLibrary(library)) throw new UnauthorizedAccessException("QQ 登录已切换");
        if (track.SongId <= 0 || !ValidMid(track.Mid)) throw new ArgumentException("QQ 歌曲标识无效", nameof(track));
        ct.ThrowIfCancellationRequested();
        using var response = await PostAsync(QqProtocol.SetLiked(library.Playlist.DirectoryId,
            library.Playlist.Id, track.SongId, liked), ct, library.Session, signBody: true).ConfigureAwait(false);
        // A write rejection does not revoke a credential that still reads this account.
        var root = response.RootElement;
        const long missing = long.MinValue;
        var gateway = Id(root, "code", missing);
        if (gateway != missing && gateway != 0)
            throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.Gateway, gateway);
        var reply = Property(root, "req_0");
        var module = Id(reply, "code", missing);
        if (module == missing) throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.InvalidReply);
        if (module != 0) throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.Module, module);
        var result = Id(Property(reply, "data"), "retCode", missing);
        if (result == missing) throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.InvalidReply);

        async Task<QqFavoriteLibrary> ReadBack()
        {
            ct.ThrowIfCancellationRequested();
            if (!IsCurrentFavoriteLibrary(library)) throw new UnauthorizedAccessException("QQ 登录已切换");
            var snapshot = await LoadFavoriteLibraryAsync(ct).ConfigureAwait(false);
            if (!IsCurrentFavoriteLibrary(library) || snapshot is null ||
                !ReferenceEquals(library.Session, snapshot.Session) || snapshot.Playlist.Id != library.Playlist.Id)
                throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.LibraryChanged);
            return snapshot;
        }

        // A duplicate operation can already have the requested state. Never replay the write.
        var confirmed = await ReadBack().ConfigureAwait(false);
        if (confirmed.Tracks.Contains(track.Mid) != liked)
        {
            if (result != 0) throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.Business, result);
            await Task.Delay(1200, ct).ConfigureAwait(false);
            confirmed = await ReadBack().ConfigureAwait(false);
            if (confirmed.Tracks.Contains(track.Mid) != liked)
                throw new QqFavoriteWriteRejectedException(QqFavoriteFailure.NotReflected, 0);
        }
        return confirmed;
    }
}
