using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace HuayuanMusic.Provider.Qq;

public sealed record QqProfile(long Id, string Name, string? Avatar, string? EuIn);

// Secret material only: nickname/avatar ride along because QQLogin carries them, but nothing is logged.
public sealed record QqSession(string MusicId, string MusicKey, string? EuIn, string? Nickname, string? Avatar,
    long ExpiresAt, string? RefreshToken, string? RefreshKey)
{
    public override string ToString() => "QQ 音乐登录会话";
}

public sealed record QqQrCode(string Token, byte[] Png);

// Code 66 = waiting for scan, 67 = scanned, 0 = confirmed (Sigx/Uin set), 65 = expired, 1 = refused.
public sealed record QqQrPoll(int Code, string Sigx, string Uin);

public sealed record QqAccountPlaylist(long Id, string Name, string? Cover, int Songs, bool Favorite);

public sealed partial class QqProvider
{
    private const int MaxQrPng = 256 * 1024;
    private readonly HttpClient login = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };
    private QqSession? session;

    public bool HasSession => Volatile.Read(ref session) is not null;
    public event Action? SessionExpired;
    internal QqSession? Session => Volatile.Read(ref session);

    public void SetSession(QqSession? value) => Volatile.Write(ref session, value);

    // A1: the ptlogin server answers with a real PNG plus the qrsig cookie that keys every poll.
    public async Task<QqQrCode> CreateQrAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri(QqProtocol.QrShow + "?" + QqProtocol.QrShowQuery()));
        request.Headers.TryAddWithoutValidation("User-Agent", QqProtocol.Agent);
        request.Headers.TryAddWithoutValidation("Referer", QqProtocol.LoginReferer);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await login.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var png = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
        if (png.Length is 0 or > MaxQrPng) throw new InvalidDataException("暂时无法生成登录二维码");
        var jar = new Dictionary<string, string>(StringComparer.Ordinal);
        Capture(response, jar);
        if (!jar.TryGetValue("qrsig", out var token) || token.Length is 0 or > 512)
            throw new InvalidDataException("登录二维码缺少凭据");
        return new(token, png);
    }

    // A2: 2s polling as the caller drives it; the callback text is the only status channel.
    public async Task<QqQrPoll> PollQrAsync(string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri(QqProtocol.QrPoll + "?" + QqProtocol.QrPollQuery(token)));
        request.Headers.TryAddWithoutValidation("User-Agent", QqProtocol.Agent);
        request.Headers.TryAddWithoutValidation("Referer", QqProtocol.LoginReferer);
        request.Headers.TryAddWithoutValidation("Cookie", "qrsig=" + token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await login.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        var args = CallbackArgs(text);
        var code = args.Length > 0 && int.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture,
            out var parsed) ? parsed : -1;
        if (code != 0) return new(code, "", "");
        var redirect = args.Length > 2 ? args[2] : "";
        var sigx = Query(redirect, "ptsigx");
        var uin = Query(redirect, "uin");
        return sigx.Length > 0 && uin.Length > 0 ? new(0, sigx, uin) : new(-1, "", "");
    }

    // A4: check_sig (p_skey) -> oauth authorize (code) -> QQLogin credential.
    public async Task<QqSession> CompleteLoginAsync(string sigx, string uin, CancellationToken ct)
    {
        if (sigx.Length is < 8 or > 512 || uin.Length is 0 or > 32 || !uin.All(char.IsDigit))
            throw new InvalidDataException("登录凭据无效，请重新扫码");
        var jar = new Dictionary<string, string>(StringComparer.Ordinal);

        using (var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri(QqProtocol.CheckSig + "?" + QqProtocol.CheckSigQuery(uin, sigx))))
        {
            request.Headers.TryAddWithoutValidation("User-Agent", QqProtocol.Agent);
            request.Headers.TryAddWithoutValidation("Referer", QqProtocol.LoginReferer);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var response = await login.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            Capture(response, jar);
        }
        if (!jar.TryGetValue("p_skey", out var pskey) || pskey.Length is 0 or > 512)
            throw new InvalidDataException("登录授权未完成，请重新扫码");

        var code = "";
        using (var request = new HttpRequestMessage(HttpMethod.Post, new Uri(QqProtocol.Authorize)))
        {
            request.Content = new FormUrlEncodedContent(QqProtocol.AuthorizeForm(QqProtocol.Hash33(pskey, 5381)));
            request.Headers.TryAddWithoutValidation("User-Agent", QqProtocol.Agent);
            request.Headers.TryAddWithoutValidation("Referer", QqProtocol.LoginReferer);
            request.Headers.TryAddWithoutValidation("Cookie", CookieHeader(jar));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var response = await login.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            Capture(response, jar);
            code = Query(response.Headers.Location?.ToString() ?? "", "code");
        }
        if (code.Length is 0 or > 512) throw new InvalidDataException("QQ 授权未返回兑换码，请重新扫码");

        using var document = await PostAsync(QqProtocol.QqLogin(code), ct).ConfigureAwait(false);
        var data = Data(document.RootElement, "登录");
        var musicId = Text(data, "str_musicid");
        if (musicId.Length == 0) musicId = Scalar(data, "musicid");
        var musicKey = Text(data, "musickey");
        if (musicId.Length == 0 || musicKey.Length == 0 || musicKey.Length > 4096)
            throw new InvalidDataException("QQ 登录凭据不完整，请重试");
        var creator = Property(data, "creator");
        var expires = Number(data, "expired_at");
        if (expires == 0) expires = Number(data, "musickey_expired_at");
        return new(musicId, musicKey,
            First(Text(data, "euin"), First(Text(data, "encrypt_uin"), Text(data, "encryptUin"))),
            First(Text(data, "nick"), First(Text(data, "nickname"), First(Text(creator, "nick"), Text(creator, "name")))),
            First(Text(data, "headurl"), First(Text(data, "avatar"), First(Text(creator, "headurl"),
                First(Text(creator, "avatarUrl"), Text(creator, "avatar"))))),
            expires, Text(data, "refresh_token"), Text(data, "refresh_key"));
    }

    // R43-cookie: the browser session the user already owns. Only uin + qm_keyst are required; the
    // credential is verified against the signed-in playlist call before it is persisted.
    public async Task<QqSession> ImportCookieAsync(string raw, CancellationToken ct)
    {
        var jar = ParseCookie(raw);
        if (!jar.TryGetValue("uin", out var rawUin) && !jar.TryGetValue("qqmusic_uin", out rawUin))
            throw new InvalidDataException("Cookie 里没有 uin，请确认复制的是 y.qq.com 的整段 Cookie");
        var uin = new string(rawUin.Where(char.IsDigit).ToArray());
        if (uin.Length is < 5 or > 12) throw new InvalidDataException("Cookie 里的 uin 不是有效的 QQ 号");
        var key = "";
        foreach (var name in new[] { "qm_keyst", "qqmusic_key", "musickey" })
            if (jar.TryGetValue(name, out var value) && value.Length is > 20 and <= 4096) { key = value; break; }
        if (key.Length == 0) throw new InvalidDataException("Cookie 里没有 qm_keyst，请重新登录网页版再复制");
        jar.TryGetValue("euin", out var euin);

        var candidate = new QqSession(uin, key, string.IsNullOrWhiteSpace(euin) ? null : euin, null, null, 0, null, null);
        var previous = Session;
        SetSession(candidate);
        try
        {
            // The playlist call is the real proof: a forged or expired qm_keyst answers 1000/1001.
            await OwnPlaylistsAsync(ct).ConfigureAwait(false);
            var profile = await ProfileAsync(ct).ConfigureAwait(false);
            if (profile.Name.Length > 0)
                candidate = candidate with { Nickname = profile.Name, Avatar = profile.Avatar };
        }
        catch (UnauthorizedAccessException error)
        {
            SetSession(previous);
            throw new InvalidDataException("Cookie 已失效，请在浏览器重新登录后复制", error);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or JsonException or HttpRequestException)
        {
            SetSession(previous);
            throw new InvalidDataException("Cookie 校验失败，请确认复制的是 y.qq.com 的整段 Cookie", error);
        }
        catch
        {
            SetSession(previous);
            throw;
        }
        return candidate;    }

    private static Dictionary<string, string> ParseCookie(string raw)
    {
        var jar = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in raw.Replace("\r", " ").Replace("\n", ";").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = part.IndexOf('=');
            if (split <= 0) continue;
            var name = part[..split].Trim();
            var value = part[(split + 1)..].Trim().Trim('"');
            if (name.Length == 0 || value.Length == 0) continue;
            jar[name] = value;
        }
        return jar;
    }

    // A6: avatar/nickname first from the credential, then from the homepage header when euin is known.
    public async Task<QqProfile> ProfileAsync(CancellationToken ct)
    {
        var current = Session ?? throw new InvalidOperationException("请先登录 QQ 音乐");
        var id = long.TryParse(new string(current.MusicId.Where(char.IsDigit).ToArray()), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        var name = current.Nickname ?? "";
        var avatar = current.Avatar;
        if (name.Length == 0 && !string.IsNullOrWhiteSpace(current.EuIn))
        {
            try
            {
                using var document = await PostAsync(QqProtocol.Homepage(current.EuIn), ct).ConfigureAwait(false);
                var data = Data(document.RootElement, "账号信息");
                name = Find(data, "nick", "nickname", "headurl", "avatarurl");
                avatar = First(avatar ?? "", Find(data, "headurl", "avatarurl", "avatar", "headpic", "logo"));
            }
            catch (Exception error) when (error is InvalidDataException or IOException or JsonException
                                              or HttpRequestException)
            {
                // Profile enrichment is cosmetic; the credential itself already proved the login.
            }
        }
        return new(id, name.Length > 0 ? name : "QQ 音乐账号", avatar, current.EuIn);
    }

    // A6: own playlists keyed by the bare numeric uin.
    public async Task<QqAccountPlaylist[]> OwnPlaylistsAsync(CancellationToken ct)
    {
        var current = Session ?? throw new InvalidOperationException("请先登录 QQ 音乐");
        var bare = new string(current.MusicId.Where(char.IsDigit).ToArray());
        if (bare.Length == 0) throw new InvalidDataException("账号信息不完整，请重新登录");
        using var document = await PostAsync(QqProtocol.OwnPlaylists(bare), ct).ConfigureAwait(false);
        return ReadLists(Data(document.RootElement, "我的歌单"), false);
    }

    // A6: favourite playlists keyed by the encrypted uin, paged.
    public async Task<QqAccountPlaylist[]> FavoritePlaylistsAsync(CancellationToken ct)
    {
        var current = Session ?? throw new InvalidOperationException("请先登录 QQ 音乐");
        var euin = current.EuIn;
        if (string.IsNullOrWhiteSpace(euin)) throw new InvalidDataException("账号信息不完整，请重新登录");
        var lists = new List<QqAccountPlaylist>();
        for (var offset = 0; offset < 600; offset += 30)
        {
            using var document = await PostAsync(QqProtocol.FavoritePlaylists(euin, offset, 30), ct)
                .ConfigureAwait(false);
            var page = ReadLists(Data(document.RootElement, "收藏歌单"), true);
            if (page.Length == 0) break;
            lists.AddRange(page);
            if (page.Length < 30) break;
        }
        return lists.DistinctBy(list => list.Id).ToArray();
    }

    internal void Expire(QqSession credentials)
    {
        if (ReferenceEquals(Interlocked.CompareExchange(ref session, null, credentials), credentials))
            SessionExpired?.Invoke();
    }

    private static string CookieHeader(IReadOnlyDictionary<string, string> jar) =>
        string.Join("; ", jar.Where(pair => pair.Key != "qrsig").Select(pair => $"{pair.Key}={pair.Value}"));

    private static void Capture(HttpResponseMessage response, IDictionary<string, string> jar)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var values)) return;
        foreach (var value in values)
        {
            var pair = value.Split(';')[0];
            var split = pair.IndexOf('=');
            if (split <= 0) continue;
            var name = pair[..split].Trim();
            var data = pair[(split + 1)..].Trim();
            if (name.Length == 0) continue;
            if (data is "deleted" or "") { jar.Remove(name); continue; }
            jar[name] = data;
        }
    }

    // ptuiCB('66','0','','0','二维码未失效。', '') - quote aware so the message keeps its commas.
    private static string[] CallbackArgs(string text)
    {
        var open = text.IndexOf('(');
        var close = text.LastIndexOf(')');
        if (open < 0 || close <= open) return [];
        var parts = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        foreach (var c in text.AsSpan(open + 1, close - open - 1))
        {
            if (quoted)
            {
                if (c is '\'' or '"') { quoted = false; parts.Add(current.ToString()); current.Clear(); }
                else current.Append(c);
                continue;
            }
            if (c is '\'' or '"') { quoted = true; continue; }
            if (char.IsWhiteSpace(c) || c == ',') continue;
            current.Append(c);
        }
        if (current.Length > 0) parts.Add(current.ToString());
        return parts.ToArray();
    }

    private static string Query(string url, string key)
    {
        if (string.IsNullOrEmpty(url)) return "";
        var index = url.IndexOf('?');
        var query = index >= 0 ? url[(index + 1)..] : url;
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = part.IndexOf('=');
            if (split <= 0 || !part[..split].Equals(key, StringComparison.Ordinal)) continue;
            return Uri.UnescapeDataString(part[(split + 1)..]);
        }
        return "";
    }

    // Playlist payloads differ between own/favourite modules; find the one array that carries ids and titles.
    private static QqAccountPlaylist[] ReadLists(JsonElement data, bool favorite)
    {
        foreach (var array in CandidateArrays(data, 3))
        {
            var lists = array.Select(item => new QqAccountPlaylist(
                    FindId(item, "dissid", "disstid", "dirid", "tid", "content_id", "id"),
                    Find(item, "title", "dissname", "name"),
                    Find(item, "coverurl", "picurl", "imgurl", "logo") is { Length: > 0 } cover ? cover : null,
                    (int)FindId(item, "songcnt", "songnum", "song_num", "total_song_num", "song_count"),
                    favorite))
                .Where(list => list.Id > 0 && list.Name.Length > 0).DistinctBy(list => list.Id).ToArray();
            if (lists.Length > 0) return lists;
        }
        return [];
    }

    private static IEnumerable<JsonElement[]> CandidateArrays(JsonElement element, int depth)
    {
        if (depth < 0) yield break;
        if (element.ValueKind == JsonValueKind.Array)
        {
            yield return element.EnumerateArray().ToArray();
            yield break;
        }
        if (element.ValueKind != JsonValueKind.Object) yield break;
        foreach (var property in element.EnumerateObject())
            if (property.Value.ValueKind == JsonValueKind.Array)
                yield return property.Value.EnumerateArray().ToArray();
        foreach (var property in element.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object) continue;
            foreach (var array in CandidateArrays(property.Value, depth - 1)) yield return array;
        }
    }

    private static long FindId(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object) return 0;
        foreach (var property in element.EnumerateObject())
        {
            if (!names.Contains(property.Name, StringComparer.OrdinalIgnoreCase)) continue;
            if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt64(out var number))
                return number;
            if (property.Value.ValueKind == JsonValueKind.String && long.TryParse(property.Value.GetString(),
                    NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
                return number;
        }
        return 0;
    }

    // musicid arrives as a number in some revisions and as a string in others.
    private static string Scalar(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value)) return "";
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.GetRawText(),
            _ => ""
        };
    }

    // Shallow-first search for the first non-empty string under any of the candidate names.
    private static string Find(JsonElement element, params string[] names)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
                if (names.Contains(property.Name, StringComparer.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { Length: > 0 } text)
                    return text;
            foreach (var property in element.EnumerateObject())
            {
                var found = Find(property.Value, names);
                if (found.Length > 0) return found;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var found = Find(item, names);
                if (found.Length > 0) return found;
            }
        }
        return "";
    }

    // Session cookies ride on every gateway call once signed in (A5).
    private string SessionCookies()
    {
        var current = Session;
        if (current is null) return "";
        return $"uin={current.MusicId}; qqmusic_uin={current.MusicId}; " +
               $"qm_keyst={current.MusicKey}; qqmusic_key={current.MusicKey}";
    }
}
