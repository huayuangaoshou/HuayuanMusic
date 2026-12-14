using HuayuanMusic.Provider.Contracts;
using System.Globalization;
using System.Text.Json;

namespace HuayuanMusic.Provider.Qq;

public sealed record QqProfile(long Id, string Name, string? Avatar, string? EuIn);

// Secret material only: nickname/avatar ride along because QQLogin carries them, but nothing is logged.
public sealed record QqSession(string MusicId, string MusicKey, string? EuIn, string? Nickname, string? Avatar,
    long ExpiresAt, string? RefreshToken, string? RefreshKey)
{
    public override string ToString() => "QQ 音乐登录会话";
}

public sealed record QqAccountPlaylist(long Id, string Name, string? Cover, int Songs, bool Favorite)
{
    public long DirectoryId { get; init; }
}

// One window can observe the same failed login on every timer tick.
public sealed class QqWebLoginAttempt
{
    private byte[]? previous;
    public bool Begin(string header)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(header);
        try
        {
            var digest = System.Security.Cryptography.SHA256.HashData(bytes);
            if (previous is not null && previous.AsSpan().SequenceEqual(digest)) return false;
            previous = digest;
            return true;
        }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
    }
}

public sealed partial class QqProvider
{
    private QqSession? session;
    private readonly SessionRequests requests = new();
    private QqSession? validatedLogin;
    private long loginAttempt;

    public bool TryAdoptLogin(QqSession candidate) => AdoptLogin(candidate, null);

    public bool TryCommitLogin(QqSession candidate, string preparedFile, string destination) =>
        AdoptLogin(candidate, () => File.Move(preparedFile, destination, true));

    // Publish only after the prepared file has been committed under the same session lock.
    private bool AdoptLogin(QqSession candidate, Action? commitPreparedFile)
    {
        lock (vipGate)
        {
            if (candidate is null || !ReferenceEquals(candidate, validatedLogin)) return false;
            validatedLogin = null;
            commitPreparedFile?.Invoke();
            SetSession(candidate);
            return true;
        }
    }
    private readonly object vipGate = new();
    private VipProbe? vipProbe;
    private sealed record VipProbe(QqSession Session, Task<(bool? Active, string? Error)> Result);

    public bool? IsVip
    {
        get
        {
            lock (vipGate)
                return vipProbe is { } probe && ReferenceEquals(Session, probe.Session) && probe.Result.IsCompletedSuccessfully
                    ? probe.Result.Result.Active : null;
        }
    }

    public async Task<string?> RefreshVipAsync(CancellationToken ct)
    {
        VipProbe probe;
        lock (vipGate)
        {
            if (Session is not { } current) return null;
            if (vipProbe is null || !ReferenceEquals(vipProbe.Session, current))
                vipProbe = new(current, ReadVipAsync());
            probe = vipProbe;
        }
        var result = await probe.Result.WaitAsync(ct).ConfigureAwait(false);
        return ReferenceEquals(Session, probe.Session) ? result.Error : null;
    }

    private async Task<(bool? Active, string? Error)> ReadVipAsync()
    {
        try
        {
            using var response = await PostAsync(QqProtocol.VipStatus(), CancellationToken.None).ConfigureAwait(false);
            var reply = Require(response.RootElement, "req_0");
            if (Id(reply, "code", -1) != 0) return (null, "GatewayRejected");
            var data = Require(reply, "data");
            var flag = Id(Property(data, "identity"), "vip", -1);
            if (flag < 0) return (null, "VipFieldMissing");
            return (flag > 0 || Id(data, "svip") > 0, null);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or HttpRequestException
                                      or JsonException or OperationCanceledException or ObjectDisposedException)
        { return (null, error.GetType().Name); }
    }

    public bool HasSession => Volatile.Read(ref session) is not null;
    public event Action? SessionExpired;
    internal QqSession? Session => Volatile.Read(ref session);

    public void SetSession(QqSession? value)
    {
        lock (vipGate)
        {
            validatedLogin = null;
            loginAttempt++;
            vipProbe = null;
            if (!ReferenceEquals(Session, value)) favoriteWriteRefusal = null;
            requests.Invalidate();
            Volatile.Write(ref session, value);
        }
    }

    private static bool ValidField(string? value) =>
        value is { Length: > 0 and <= 4096 } && value.All(c => c is >= '!' and <= '~' && c is not (';' or '"'));

    public static bool IsRestorable(QqSession? value) =>
        value is { MusicId.Length: >= 5 and <= 12, MusicKey.Length: > 20 } &&
        value.MusicId.All(char.IsAsciiDigit) && value.MusicId.Any(c => c != '0') &&
        ValidField(value.MusicKey) && (value.EuIn is null || ValidField(value.EuIn)) &&
        (value.ExpiresAt == 0 || value.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    public static bool LoginField(string name) =>
        name is "uin" or "qqmusic_uin" or "qm_keyst" or "qqmusic_key" or "musickey" or "euin";

    public static string? WebLoginHeader(IEnumerable<(string Name, string Value)> cookies)
    {
        var fields = new List<string>();
        foreach (var (name, value) in cookies)
        {
            if (!LoginField(name) || string.IsNullOrEmpty(value)) continue;
            if (!ValidField(value)) return null;
            fields.Add($"{name}={value}");
        }
        try
        {
            var login = ParseLogin(string.Join("; ", fields));
            var header = $"uin={login.MusicId}; qm_keyst={login.MusicKey}";
            return login.EuIn is null ? header : header + $"; euin={login.EuIn}";
        }
        catch (InvalidDataException) { return null; }
    }

    private static QqSession ParseLogin(string raw)
    {
        var jar = ParseCookie(raw);
        if (!jar.TryGetValue("uin", out var rawUin) && !jar.TryGetValue("qqmusic_uin", out rawUin))
            throw new InvalidDataException("Cookie 里没有 uin，请确认复制的是 y.qq.com 的整段 Cookie");
        static string Account(string rawId)
        {
            var digits = rawId.StartsWith('o') || rawId.StartsWith('O') ? rawId[1..] : rawId;
            if (digits.Length is < 5 or > 12 || !digits.All(char.IsAsciiDigit) || digits.All(c => c == '0'))
                throw new InvalidDataException("Cookie 里的 uin 不是有效的 QQ 号");
            return digits;
        }
        var uin = Account(rawUin);
        if (jar.TryGetValue("qqmusic_uin", out var musicId) && Account(musicId).TrimStart('0') != uin.TrimStart('0'))
            throw new InvalidDataException("QQ 登录账号不一致，请重新登录");
        var key = "";
        foreach (var name in new[] { "qm_keyst", "qqmusic_key", "musickey" })
            if (jar.TryGetValue(name, out var value) && value.Length is > 20 and <= 4096) { key = value; break; }
        if (key.Length == 0) throw new InvalidDataException("Cookie 里没有 qm_keyst，请重新登录网页版再复制");
        jar.TryGetValue("euin", out var euin);

        return new QqSession(uin, key, euin, null, null, 0, null, null);
    }

    public async Task<QqSession> ImportCookieAsync(string raw, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var candidate = ParseLogin(raw);
        var uin = candidate.MusicId;
        CancellationToken lifetime;
        long attempt;
        lock (vipGate)
        {
            validatedLogin = null;
            attempt = ++loginAttempt;
            lifetime = requests.Capture();
        }
        try
        {
            // Probe only the proposed login. Never expose it to ordinary traffic until adopted.
            using var proof = await SessionRequests.RunAsync(lifetime, ct,
                token => SendPostAsync(QqProtocol.OwnPlaylists(uin),token,candidate,false)).ConfigureAwait(false);
            CheckGateway(proof.RootElement);
            var data = Data(proof.RootElement, "我的歌单", candidate);
            if (Property(data, "v_playlist").ValueKind != JsonValueKind.Array && ReadLists(data, false).Length == 0)
                throw new InvalidDataException("QQ 账号歌单返回不完整");
            // Optional profile details are loaded by ProfileAsync after adoption.
        }
        catch (Exception error) when (error is UnauthorizedAccessException or InvalidDataException or IOException
                                      or JsonException or HttpRequestException)
        {
            throw new InvalidDataException("QQ 登录校验未通过，请重新登录", error);
        }
        lock (vipGate)
        {
            ct.ThrowIfCancellationRequested();
            if (attempt != loginAttempt || lifetime.IsCancellationRequested)
                throw new InvalidDataException("QQ 登录请求已过期");
            return validatedLogin = candidate;
        }
    }

    private static Dictionary<string, string> ParseCookie(string raw)
    {
        var jar = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in raw.Replace("\r", " ").Replace("\n", ";").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = part.IndexOf('=');
            if (split <= 0) continue;
            var name = part[..split].Trim();
            var value = part[(split + 1)..].Trim().Trim('"');
            name = name.ToLowerInvariant();
            if (!LoginField(name) || value.Length == 0) continue;
            if (!ValidField(value) || (jar.TryGetValue(name, out var previous) && previous != value))
                throw new InvalidDataException("QQ 登录字段无效或重复且不一致");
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
                using var document = await PostAsync(QqProtocol.Homepage(current.EuIn), ct, current).ConfigureAwait(false);
                var data = Data(document.RootElement, "账号信息", current);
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

    public async Task<QqAccountPlaylist[]> OwnPlaylistsAsync(CancellationToken ct) =>
        (await LoadPlaylistIndexAsync(ct).ConfigureAwait(false)).Playlists;

    public Task<QqPlaylistIndex> LoadPlaylistIndexAsync(CancellationToken ct) =>
        ReadPlaylistIndexAsync(Session ?? throw new InvalidOperationException("请先登录 QQ 音乐"), ct);

    private static void RequirePlaylistSession(QqSession current)
    {
        if (string.IsNullOrEmpty(current.MusicId) || !current.MusicId.All(char.IsAsciiDigit) ||
            current.MusicId.All(c => c == '0') ||
            (current.ExpiresAt > 0 && current.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            throw new UnauthorizedAccessException("QQ 会话无效或已过期");
    }

    private async Task<QqPlaylistIndex> ReadPlaylistIndexAsync(QqSession current, CancellationToken ct)
    {
        RequirePlaylistSession(current);
        using var document = await PostAsync(QqProtocol.OwnPlaylists(current.MusicId), ct, current).ConfigureAwait(false);
        CheckGateway(document.RootElement);
        var data = Data(document.RootElement, "我的歌单", current);
        if (Property(data, "v_playlist").ValueKind == JsonValueKind.Undefined)
            return new(current, ReadLists(data, false), null);
        var all = Items(data, "v_playlist").Select(item =>
        {
            var count = Id(item, "songNum", -1);
            return new QqAccountPlaylist(Id(item, "tid"), Title(Text(item, "dirName")), ArtworkUrl(Text(item, "picUrl")),
                count is >= 0 and <= int.MaxValue ? (int)count : -1, false) { DirectoryId = Id(item, "dirId") };
        }).ToArray();
        // Validate the raw directory before navigation removes duplicate or untitled rows.
        var system = all.Where(list => list.DirectoryId == 201).ToArray();
        var visible = all.Where(list => list.Id > 0 && list.Name.Length > 0)
            .DistinctBy(list => list.Id).Select(list=>list.Songs < 0 ? list with { Songs=0 } : list).ToArray();
        return new(current, visible, system.Length == 1 && system[0].Id > 0 ? system[0] : null);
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
            using var document = await PostAsync(QqProtocol.FavoritePlaylists(euin, offset, 30), ct, current)
                .ConfigureAwait(false);
            var page = ReadLists(Data(document.RootElement, "收藏歌单",current), true);
            if (page.Length == 0) break;
            lists.AddRange(page);
            if (page.Length < 30) break;
        }
        return lists.DistinctBy(list => list.Id).ToArray();
    }

    internal void Expire(QqSession credentials)
    {
        lock (vipGate)
        {
            if (!ReferenceEquals(Session, credentials)) return;
            SetSession(null);
        }
        SessionExpired?.Invoke();
    }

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
    private static string SessionCookies(QqSession? current)
    {
        if (current is null) return "";
        return $"uin={current.MusicId}; qqmusic_uin={current.MusicId}; " +
               $"qm_keyst={current.MusicKey}; qqmusic_key={current.MusicKey}";
    }
}
