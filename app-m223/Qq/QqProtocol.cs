using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HuayuanMusic.Provider.Qq;

// R40 A1: wire formats fixed by the batch spec, independently implemented from the last MIT revision
// (754752fb) of the reference client. Guest state only: comm.ct=19, no signing.
internal static class QqProtocol
{
    internal const string Gateway = "https://u.y.qq.com/cgi-bin/musicu.fcg";
    internal const string MediaRoot = "https://isure.stream.qqmusic.qq.com/";
    internal const string Agent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    internal const string Origin = "https://y.qq.com";
    internal const string Referer = "https://y.qq.com/";

    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    internal static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);

    // (rand(1,20) × 2^54) + (rand(0,2^22) × 2^32) + (now_ms % 86_400_000)
    internal static string NewSearchId()
    {
        var high = RandomNumberGenerator.GetInt32(1, 21);
        var middle = RandomNumberGenerator.GetInt32(0, 4194304);
        var low = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % 86400000;
        return ((high * 18014398509481984L) + (middle * 4294967296L) + low).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static string NewGuid() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    internal static object Search(string query, int pageNumber) => new
    {
        comm = Guest(),
        req_0 = new
        {
            module = "music.search.SearchCgiService",
            method = "DoSearchForQQMusicMobile",
            param = new
            {
                searchid = NewSearchId(),
                query,
                search_type = 0,
                num_per_page = 30,
                page_num = pageNumber,
                highlight = 1,
                grp = 1
            }
        }
    };

    internal static object Vkey(string mid) => new
    {
        comm = Guest(),
        req_0 = new
        {
            module = "music.vkey.GetVkey",
            method = "UrlGetVkey",
            param = new
            {
                uin = "0",
                filename = new[] { "M500" + mid + mid + ".mp3" },
                guid = NewGuid(),
                songmid = new[] { mid },
                songtype = new[] { 0 },
                ctx = 0
            }
        }
    };

    internal static object Lyric(string mid) => new
    {
        comm = Guest(),
        req_0 = new
        {
            module = "music.musichallSong.PlayLyricInfo",
            method = "GetPlayLyricInfo",
            param = new { songMID = mid, qrc = 0, trans = 1, roma = 0 }
        }
    };

    internal static object Toplists() => Catalog("music.musicToplist.Toplist", "GetAll", new { });

    internal static object Toplist(long id) =>
        Catalog("music.musicToplist.Toplist", "GetDetail", new { topId = id, offset = 0, num = 30 });

    internal static object TrackInfo(long[] ids) =>
        Catalog("music.trackInfo.UniformRuleCtrl", "CgiGetTrackInfo",
            new { types = new int[ids.Length], modify_stamp = new int[ids.Length], ctx = 0, client = 1, ids });

    internal static object Playlist(long id, int offset, int count) =>
        Catalog("music.srfDissInfo.DissInfo", "CgiGetDiss",
            new { disstid = id, dirid = 0, tag = 1, song_begin = offset, song_num = count,
                userinfo = 1, orderlist = 1, onlysonglist = 0 });

    internal static Uri Plaza() => new(
        FormattableString.Invariant($"https://c.y.qq.com/splcloud/fcgi-bin/fcg_get_diss_by_tag.fcg?picmid=1&rnd={Random.Shared.NextDouble():F10}") +
        "&g_tk=5381&loginUin=0&hostUin=0&format=json&inCharset=utf8&outCharset=utf-8&notice=0" +
        "&platform=yqq.json&needNewCode=0&categoryId=10000000&sortId=5&sin=0&ein=7");

    private static object Catalog(string module, string method, object parameters) =>
        new { comm = Guest(), req_0 = new { module, method, param = parameters } };

    // Guest comm: ct=19 (mobile client), cv=0, json — the exact triple verified in the sandbox probe.
    private static object Guest() => new { ct = 19, cv = 0, format = "json" };

    internal static Uri Media(string purl) => new(MediaRoot + purl);
}
