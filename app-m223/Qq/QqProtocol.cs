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
    internal const string QrShow = "https://ssl.ptlogin2.qq.com/ptqrshow";
    internal const string QrPoll = "https://ssl.ptlogin2.qq.com/ptqrlogin";
    internal const string CheckSig = "https://ssl.ptlogin2.graph.qq.com/check_sig";
    internal const string Authorize = "https://graph.qq.com/oauth2.0/authorize";
    internal const string LoginJump = "https://graph.qq.com/oauth2.0/login_jump";
    internal const string LoginReferer = "https://xui.ptlogin2.qq.com/";
    internal const string RedirectUri = "https://y.qq.com/portal/wx_redirect.html?login_type=1&surl=https://y.qq.com/";
    internal const string AppId = "716027609";
    internal const string ClientId = "100497308";
    internal const string Daid = "383";
    internal const string QqThirdAid = "100497308";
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

    // Signed-in playback asks the same gateway with the account's uin so the server decides the tier;
    // guest callers keep uin=0 and never see a VIP purl.
    internal static object Vkey(string mid, string mediaMid, string uin)
    {
        var signedIn = uin.Length > 0;
        var filename = "M500" + (string.IsNullOrWhiteSpace(mediaMid) ? mid : mediaMid) + mid + ".mp3";
        return new
        {
            comm = signedIn
                ? new
                {
                    ct = 24, cv = 0, tmeAppID = "qqmusic", format = "json", inCharset = "utf-8",
                    outCharset = "utf-8", tmeLoginType = 2, uin
                }
                : Guest(),
            req_0 = new
            {
                module = "music.vkey.GetVkey",
                method = "UrlGetVkey",
                param = new
                {
                    uin = signedIn ? uin : "0",
                    filename = new[] { filename },
                    guid = NewGuid(),
                    songmid = new[] { mid },
                    songtype = new[] { 0 },
                    ctx = 0
                }
            }
        };
    }

    internal static object CommentCount(long songId) => new
    {
        comm = Guest(),
        req_0 = new
        {
            module = "music.globalComment.CommentCountSrv",
            method = "GetCmCount",
            param = new
            {
                request = new
                {
                    biz_id = songId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    biz_type = 1, biz_sub_type = 2
                }
            }
        }
    };

    internal static object HotComments(long songId, int pageNum, string lastSeq) => new
    {
        comm = Guest(),
        req_0 = new
        {
            module = "music.globalComment.CommentRead",
            method = "GetHotCommentList",
            param = new
            {
                BizType = 1, BizId = songId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                BizSubType = 2, LastCommentSeqNo = lastSeq, PageSize = 15, PageNum = pageNum,
                HotType = 1, WithAirborne = 0, PicEnable = 1
            }
        }
    };

    internal static object NewComments(long songId, int pageNum, string lastSeq) => new
    {
        comm = Guest(),
        req_0 = new
        {
            module = "music.globalComment.CommentRead",
            method = "GetNewCommentList",
            param = new
            {
                PageSize = 15, PageNum = pageNum, HashTagID = "",
                BizType = 1, PicEnable = 1, LastCommentSeqNo = lastSeq, SelfSeeEnable = 1,
                BizId = songId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                AudioEnable = 1, BizSubType = 2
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

    // A3: hash33 - shifting accumulate over the raw characters, 31-bit truncation (login ptqrtoken / g_tk).
    internal static int Hash33(string value, int seed = 0)
    {
        var hash = seed;
        foreach (var c in value) hash = (hash << 5) + hash + c;
        return hash & 0x7FFFFFFF;
    }

    internal static string QrShowQuery() => string.Join("&",
        "appid=" + AppId, "e=2", "l=M", "s=3", "d=72", "v=4",
        "t=" + Random.Shared.NextDouble().ToString("F16", System.Globalization.CultureInfo.InvariantCulture),
        "daid=" + Daid, "pt_3rd_aid=" + QqThirdAid);

    internal static string QrPollQuery(string token) => string.Join("&",
        "u1=" + Uri.EscapeDataString(LoginJump),
        "ptqrtoken=" + Hash33(token).ToString(System.Globalization.CultureInfo.InvariantCulture),
        "ptredirect=0", "h=1", "t=1", "g=1", "from_ui=1", "ptlang=2052",
        "action=0-0-" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
        "js_ver=20102616", "js_type=1", "pt_uistyle=40",
        "aid=" + AppId, "daid=" + Daid, "pt_3rd_aid=" + QqThirdAid, "has_onekey=1");

    internal static string CheckSigQuery(string uin, string sigx) => string.Join("&",
        "uin=" + Uri.EscapeDataString(uin),
        "pttype=1", "service=ptqrlogin", "nodirect=0",
        "ptsigx=" + Uri.EscapeDataString(sigx),
        "s_url=" + Uri.EscapeDataString(LoginJump),
        "ptlang=2052", "ptredirect=100",
        "aid=" + AppId, "daid=" + Daid,
        "j_later=0", "low_login_hour=0", "regmaster=0", "pt_login_type=3",
        "pt_aid=0", "pt_aaid=16", "pt_light=0", "pt_3rd_aid=" + QqThirdAid);

    internal static Dictionary<string, string> AuthorizeForm(int gtk) => new()
    {
        ["response_type"] = "code",
        ["client_id"] = ClientId,
        ["redirect_uri"] = RedirectUri,
        ["scope"] = "get_user_info,get_app_friends",
        ["state"] = "state",
        ["switch"] = "",
        ["from_ptlogin"] = "1",
        ["src"] = "1",
        ["update_auth"] = "1",
        ["openapi"] = "1010_1030",
        ["g_tk"] = gtk.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["auth_time"] = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000)
            .ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["ui"] = NewGuid()
    };

    internal static object QqLogin(string code) => new
    {
        comm = LoginComm(2),
        req_0 = new { module = "QQConnectLogin.LoginServer", method = "QQLogin", param = new { code } }
    };

    internal static object OwnPlaylists(string uin) =>
        Login("music.musicasset.PlaylistBaseRead", "GetPlaylistByUin", new { uin });

    internal static object FavoritePlaylists(string euin, int offset, int size) =>
        Login("music.musicasset.PlaylistFavRead", "CgiGetPlaylistFavInfo", new { uin = euin, offset, size });

    internal static object Homepage(string euin) =>
        Login("music.UnifiedHomepage.UnifiedHomepageSrv", "GetHomepageHeader", new { uin = euin, IsQueryTabDetail = 1 });

    private static object Login(string module, string method, object parameters) =>
        new { comm = LoginComm(2), req_0 = new { module, method, param = parameters } };

    // Signed-in comm: tmeLoginType 2 = QQ account, mobile ct like the guest probes.
    private static object LoginComm(int loginType) => new
    {
        ct = 24, cv = 0, tmeAppID = "qqmusic", format = "json",
        inCharset = "utf-8", outCharset = "utf-8", tmeLoginType = loginType
    };

    // Guest comm: ct=19 (mobile client), cv=0, json — the exact triple verified in the sandbox probe.
    private static object Guest() => new { ct = 19, cv = 0, format = "json" };

    internal static Uri Media(string purl) => new(MediaRoot + purl);
}
