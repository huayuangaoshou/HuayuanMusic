using System.Text.Json;

namespace HuayuanMusic.Provider.Qq;

public sealed class QqFavoriteWriteRejectedException() : QqPlaybackException("QQ 音乐未确认红心写入");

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
        var reply = Require(response.RootElement, "req_0");
        if (Id(reply, "code", -1) != 0)
            throw new QqFavoriteWriteRejectedException();
        var data = Require(reply, "data");
        if (Id(data, "retCode", -1) == -1) throw new QqFavoriteWriteRejectedException();
        if (!IsCurrentFavoriteLibrary(library)) throw new UnauthorizedAccessException("QQ 登录已切换");

        // A duplicate add/remove may be reported as a business error. Only the
        // current playlist readback may establish that the requested state is met.
        var confirmed = await LoadFavoriteLibraryAsync(ct).ConfigureAwait(false);
        if (!IsCurrentFavoriteLibrary(library) || confirmed is null || confirmed.Playlist.Id != library.Playlist.Id ||
            !ReferenceEquals(library.Session, confirmed.Session) ||
            confirmed.Tracks.Contains(track.Mid) != liked)
            throw new QqFavoriteWriteRejectedException();
        return confirmed;
    }
}
