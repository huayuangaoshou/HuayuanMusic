using System.Text.Json;

namespace HuayuanMusic.Provider.Qq;

public sealed record QqCollection(string Name, string Description, string? Cover, string Released = "");
public sealed record QqAlbumCard(string Mid, string Name, string? Cover);
public sealed record QqAlbumPage(QqAlbumCard[] Albums, int NextOffset, bool HasMore);

public sealed partial class QqProvider
{
    private const int CollectionPageSize = 30;
    private const int FavoriteLimit = 999;

    private static bool ValidMid(string mid) => mid.Length is > 0 and <= 32 && mid.All(char.IsAsciiLetterOrDigit);
    private static void DemandMid(string mid)
    {
        if (!ValidMid(mid)) throw new ArgumentException("QQ 曲库标识无效", nameof(mid));
    }

    private static string? AlbumCover(string mid) => ValidMid(mid)
        ? $"https://y.gtimg.cn/music/photo_new/T002R300x300M000{mid}.jpg" : null;

    public async Task<QqCollection> SingerAsync(string mid, CancellationToken ct)
    {
        DemandMid(mid);
        using var doc = await PostAsync(QqProtocol.SingerDetail(mid), ct).ConfigureAwait(false);
        var singers = Items(Data(doc.RootElement, "歌手"), "singer_list");
        if (!singers.MoveNext()) throw new InvalidDataException("QQ 歌手资料为空");
        var item = singers.Current;
        var info = Require(item, "basic_info");
        if (!string.Equals(Text(info, "singer_mid"), mid, StringComparison.Ordinal))
            throw new InvalidDataException("QQ 歌手标识不匹配");
        var cover = ArtworkUrl(Text(Property(item, "pic"), "pic")) ??
            $"https://y.gtimg.cn/music/photo_new/T001R300x300M000{mid}.jpg";
        return new(Title(Text(info, "name")), Title(Text(Property(item, "ex_info"), "desc")), cover);
    }

    public async Task<QqCollection> AlbumAsync(string mid, CancellationToken ct)
    {
        DemandMid(mid);
        using var doc = await PostAsync(QqProtocol.AlbumDetail(mid), ct).ConfigureAwait(false);
        var info = Require(Data(doc.RootElement, "专辑"), "basicInfo");
        if (!string.Equals(Text(info, "albumMid"), mid, StringComparison.Ordinal))
            throw new InvalidDataException("QQ 专辑标识不匹配");
        return new(Title(Text(info, "albumName")), Title(Text(info, "desc")), AlbumCover(mid), Text(info, "publishDate"));
    }

    public async Task<QqAlbumPage> SingerAlbumsAsync(string mid, int offset, CancellationToken ct)
    {
        DemandMid(mid);
        using var doc = await PostAsync(QqProtocol.SingerAlbums(mid, offset, CollectionPageSize), ct).ConfigureAwait(false);
        var data = Data(doc.RootElement, "歌手专辑");
        var items = Items(data, "albumList").ToArray();
        var albums = items.Select(item => new QqAlbumCard(Text(item, "albumMid"), Title(Text(item, "albumName")),
            AlbumCover(Text(item, "albumMid")))).Where(album => ValidMid(album.Mid) && album.Name.Length > 0).ToArray();
        var next = offset + items.Length;
        return new(albums, next, items.Length > 0 && next < Id(data, "total"));
    }

    public async Task<QqPlaylistPage> CollectionTracksAsync(string mid, bool artist, int offset, CancellationToken ct)
    {
        DemandMid(mid);
        using var doc = await PostAsync(artist ? QqProtocol.SingerSongs(mid, offset, CollectionPageSize) :
            QqProtocol.AlbumSongs(mid, offset, CollectionPageSize), ct).ConfigureAwait(false);
        var data = Data(doc.RootElement, artist ? "热门歌曲" : "专辑曲目");
        var items = Items(data, "songList").ToArray();
        var next = offset + items.Length;
        return new(items.Select(item => ReadTrack(Property(item, "songInfo"))).OfType<QqTrack>().ToArray(),
            next, items.Length > 0 && next < Id(data, "totalNum"));
    }

    public async Task<HashSet<string>> LikedMidsAsync(IReadOnlyList<QqAccountPlaylist> own, CancellationToken ct)
    {
        var session = Session;
        var list = own.FirstOrDefault(item => item.DirectoryId == 201 && item.Name.Contains("我喜欢", StringComparison.Ordinal))
            ?? own.FirstOrDefault(item => item.Name.Contains("我喜欢", StringComparison.Ordinal));
        var mids = new HashSet<string>(StringComparer.Ordinal);
        if (session is null || list is null) return mids;
        for (var offset = 0; offset < FavoriteLimit && ReferenceEquals(Session, session);)
        {
            var page = await ReadPlaylistTracksAsync(list.Id, offset, Math.Min(CollectionPageSize, FavoriteLimit-offset), ct)
                .ConfigureAwait(false);
            foreach (var track in page.Tracks) mids.Add(track.Mid);
            if (!page.HasMore || page.NextOffset <= offset) break;
            offset = page.NextOffset;
        }
        return ReferenceEquals(Session, session) ? mids : new(StringComparer.Ordinal);
    }
}
