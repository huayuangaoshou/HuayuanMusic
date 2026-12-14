using System.Globalization;
using System.Text;
using System.Text.Json;
using HuayuanMusic.Provider.Contracts;

namespace HuayuanMusic.Provider.Qq;

public sealed record QqTrack(string Mid, string Title, string Artist, string Album, int Seconds, string? Cover, bool PayPlay,
    string MediaMid)
{
    public long SongId { get; init; }
    public string SingerMid { get; init; } = "";
    public string AlbumMid { get; init; } = "";
    public override string ToString() => $"{Title} · {Artist}";
}

public class QqPlaybackException(string message) : IOException(message);

public sealed class QqMediaDeniedException() : QqPlaybackException("QQ 音乐未提供该歌曲的可播放音源");

// Public guest catalog, search, free-track media and standard LRC.
public sealed partial class QqProvider : IProviderModule
{
    public const string Identity = "qq";
    private const int MaxJson = 8 * 1024 * 1024;
    private const int MaxMedia = 128 * 1024 * 1024;
    private static readonly string[] AllowedApiHosts = ["u.y.qq.com", "c.y.qq.com"];
    private static readonly Uri Gateway = new(QqProtocol.Gateway);
    private readonly HttpClient api = CreateClient();
    private readonly HttpClient media = CreateClient();
    private readonly IProviderPlaylistReader playlists = new GuestPlaylistReader();
    private int disposed;

    public string ProviderId => Identity;
    public ProviderCapability Capabilities => ProviderCapability.MediaResolve;
    public IProviderPlaylistReader PlaylistReader => playlists;

    public async Task<QqTrack[]> SearchAsync(string query, int pageNumber, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        if (pageNumber < 1) pageNumber = 1;
        using var document = await PostAsync(QqProtocol.Search(query.Trim(), pageNumber), ct).ConfigureAwait(false);
        var data = Data(document.RootElement, "搜索");
        var body = Require(data, "body");
        if (!body.TryGetProperty("item_song", out var items) || items.ValueKind != JsonValueKind.Array) return [];
        return items.EnumerateArray().Select(item => ReadTrack(item)).OfType<QqTrack>().ToArray();
    }

    public async Task<(string Original, string Translation)> LyricsAsync(string mid, CancellationToken ct)
    {
        using var document = await PostAsync(QqProtocol.Lyric(mid), ct).ConfigureAwait(false);
        var data = Data(document.RootElement, "歌词");
        return (Decode(Text(data, "lyric")), Decode(Text(data, "trans")));
    }

    // purl is empty for VIP/copyright tracks in guest state; callers turn that into the two-tier failure copy.
    // Signed in, the same request carries uin and the session cookie so the server picks the entitled tier.
    public Task<Uri> ResolveAsync(string mid, CancellationToken ct) => ResolveAsync(mid, mid, ct);

    public async Task<Uri> ResolveAsync(string mid, string mediaMid, CancellationToken ct)
    {
        Task<JsonDocument> pending;
        lock (vipGate)
        {
            var current = Session;
            pending = PostAsync(QqProtocol.Vkey(mid, mediaMid, current?.MusicId ?? ""), ct, current);
        }
        using var document = await pending.ConfigureAwait(false);
        var data = Data(document.RootElement, "播放地址");
        if (!data.TryGetProperty("midurlinfo", out var infos) || infos.ValueKind != JsonValueKind.Array ||
            infos.GetArrayLength() == 0)
            throw new QqMediaDeniedException();
        var purl = Text(infos[0], "purl");
        if (string.IsNullOrWhiteSpace(purl)) throw new QqMediaDeniedException();
        var address = QqProtocol.Media(purl);
        if (!Allowed(address)) throw new InvalidDataException("音源地址不在白名单内");
        return address;
    }

    public Task<(Uri Source, MemoryStream Stream)> OpenPlaybackAsync(string mid, CancellationToken ct) =>
        OpenPlaybackAsync(mid, mid, ct);

    public async Task<(Uri Source, MemoryStream Stream)> OpenPlaybackAsync(string mid, string mediaMid, CancellationToken ct)
    {
        var source = await ResolveAsync(mid, mediaMid, ct).ConfigureAwait(false);
        return (source, await OpenMediaAsync(source, ct).ConfigureAwait(false));
    }

    public async Task<MemoryStream> OpenMediaAsync(Uri url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        for (var redirect = 0; redirect <= 4; redirect++)
        {
            if (!Allowed(url)) throw new InvalidDataException("不支持该资源地址");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", QqProtocol.Agent);
            request.Headers.TryAddWithoutValidation("Referer", QqProtocol.Referer);
            using var response = await media.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
            {
                url = new Uri(url, next);
                continue;
            }
            response.EnsureSuccessStatusCode();
            var length = response.Content.Headers.ContentLength;
            if (length is > MaxMedia) throw new InvalidDataException("音源超出大小限制");
            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var buffer = new MemoryStream(length is > 0 and <= MaxMedia ? (int)length.Value : 1 << 20);
            try
            {
                var chunk = new byte[81920];
                int read;
                while ((read = await source.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
                {
                    if (buffer.Length + read > MaxMedia) throw new InvalidDataException("音源超出大小限制");
                    buffer.Write(chunk, 0, read);
                }
                if (buffer.Length == 0) throw new InvalidDataException("音源为空");
                buffer.Position = 0;
                return buffer;
            }
            catch
            {
                buffer.Dispose();
                throw;
            }
        }
        throw new InvalidDataException("音源重定向过多");
    }

    private Task<JsonDocument> PostAsync(object payload, CancellationToken ct,
        QqSession? boundSession = null, bool signBody = false)
    {
        CancellationToken lifetime;
        QqSession? current;
        lock (vipGate)
        {
            current = Session;
            if (boundSession != null && !ReferenceEquals(boundSession, current))
                throw new UnauthorizedAccessException("QQ 登录已切换");
            lifetime = requests.Capture();
        }
        return SessionRequests.RunAsync(lifetime,ct,token => SendPostAsync(payload,token,current,signBody));
    }

    private async Task<JsonDocument> SendPostAsync(object payload, CancellationToken ct,
        QqSession? current, bool signBody)
    {
        var body = Encoding.UTF8.GetBytes(QqProtocol.Serialize(payload));
        var address = signBody
            ? new UriBuilder(Gateway) { Query = "sign=" + Uri.EscapeDataString(QqWriteSignature.Create(body)) }.Uri
            : Gateway;
        using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new("application/json") { CharSet = "utf-8" };
        request.Headers.TryAddWithoutValidation("Origin", QqProtocol.Origin);
        request.Headers.TryAddWithoutValidation("Referer", QqProtocol.Referer);
        var cookies = SessionCookies(current);
        if (cookies.Length > 0) request.Headers.TryAddWithoutValidation("Cookie", cookies);
        return await ReadJsonAsync(request, ct).ConfigureAwait(false);
    }

    private async Task<JsonDocument> ReadJsonAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var address = request.RequestUri;
        if (address?.Scheme != Uri.UriSchemeHttps || !AllowedApiHosts.Contains(address.Host, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("网关地址不在白名单内");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        request.Headers.TryAddWithoutValidation("User-Agent", QqProtocol.Agent);
        using var response = await api.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaxJson) throw new InvalidDataException("QQ 响应过大");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var buffer = new MemoryStream();
        var chunk = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxJson) throw new InvalidDataException("QQ 响应过大");
            buffer.Write(chunk, 0, read);
        }
        buffer.Position = 0;
        return await JsonDocument.ParseAsync(buffer, cancellationToken: timeout.Token).ConfigureAwait(false);
    }

    // req_0.code == 0 gates every payload; -1 means the module answered with an error envelope.
    // Only a request bound to an explicit account may expire that account.
    private JsonElement Data(JsonElement root, string label, QqSession? boundSession = null)
    {
        var req = Require(root, "req_0");
        var code = req.TryGetProperty("code", out var value) && value.TryGetInt32(out var parsed) ? parsed : -1;
        if (code != 0)
        {
            if (boundSession is { } current && code is 1000 or 1001 or 3001)
            {
                Expire(current);
                throw new UnauthorizedAccessException("QQ 音乐登录已失效");
            }
            throw new QqPlaybackException($"QQ {label}失败（code={code.ToString(CultureInfo.InvariantCulture)}）");
        }
        return Require(req, "data");
    }

    private static string Singers(JsonElement item)
    {
        if (!item.TryGetProperty("singer", out var singer) || singer.ValueKind != JsonValueKind.Array) return "";
        var names = new List<string>();
        foreach (var entry in singer.EnumerateArray())
        {
            var name = Text(entry, "name");
            if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
        }
        return string.Join("/", names);
    }

    private static string Decode(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64)) return "";
        if (base64.TrimStart().StartsWith('[')) return base64.Replace("\r\n", "\n").Trim();
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(base64)).Replace("\r\n", "\n").Trim();
        }
        catch (FormatException)
        {
            return "";
        }
    }

    private static JsonElement Require(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) ? value : throw new InvalidDataException($"QQ 响应缺少字段 {name}");

    private static string Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static int Number(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value)) return 0;
        return value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetInt32(out var number) ? number : 0,
            JsonValueKind.String => int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var parsed) ? parsed : 0,
            _ => 0
        };
    }

    private static bool Allowed(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps &&
        (uri.Host is "u.y.qq.com" or "isure.stream.qqmusic.qq.com");

    private static HttpClient CreateClient() => new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        SetSession(null);
        api.Dispose();
        media.Dispose();
    }

    // The desktop workspace reads playlists through the typed account methods; this slot stays explicit.
    private sealed class GuestPlaylistReader : IProviderPlaylistReader
    {
        public Task<IReadOnlyList<ProviderPlaylist>> ReadAsync(string accountAlias, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("QQ 歌单由工作空间页面直接读取");
    }
}
