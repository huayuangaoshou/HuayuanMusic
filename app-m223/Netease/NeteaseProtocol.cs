using System.Numerics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace HuayuanMusic.Provider.Netease;

// Wire formats independently implemented from the R32-b v2 protocol specification.
// Reference: https://github.com/NeteaseCloudMusicApiEnhanced/api-enhanced/tree/bd407cee817f2159e6ee6658a018b0b7e3a46327
internal static class NeteaseProtocol
{
    private const string Alphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    private const string PresetKey = "0CoJUm6Qyw8W8jud";
    private const string PublicKey = """
        -----BEGIN PUBLIC KEY-----
        MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQDgtQn2JZ34ZC28NWYpAUd98iZ37BUrX/aKzmFbt7clFSs6sXqHauqKWqdtLkF2KexO40H1YTX8z2lSgBBOAxLsvaklV8k4cBFK9snQXE9/DDaFt6Rr7iVZMldczhC0JNgTz+SHXT6CBHuX3e9SdB1Ua44oncaTWz7OBGLbCiK45wIDAQAB
        -----END PUBLIC KEY-----
        """;
    private static readonly byte[] Iv = "0102030405060708"u8.ToArray();
    private static readonly byte[] EapiKey = "e82ckenh8dichen8"u8.ToArray();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);

    internal static (string Params, string EncSecKey) Weapi<T>(T payload, string? fixedSecret = null)
    {
        var secret = fixedSecret ?? RandomNumberGenerator.GetString(Alphabet, 16);
        using var aes = Aes.Create();
        aes.Key = Encoding.ASCII.GetBytes(PresetKey);
        var first = Convert.ToBase64String(aes.EncryptCbc(Encoding.UTF8.GetBytes(Serialize(payload)), Iv));
        aes.Key = Encoding.ASCII.GetBytes(secret);
        var encrypted = Convert.ToBase64String(aes.EncryptCbc(Encoding.ASCII.GetBytes(first), Iv));

        using var rsa = RSA.Create();
        rsa.ImportFromPem(PublicKey);
        var key = rsa.ExportParameters(false);
        var reversed = Encoding.ASCII.GetBytes(secret);
        Array.Reverse(reversed);
        var number = BigInteger.ModPow(new(reversed, true, true),
            new(key.Exponent!, true, true), new(key.Modulus!, true, true));
        return (encrypted, Convert.ToHexStringLower(number.ToByteArray(true, true)).PadLeft(rsa.KeySize / 4, '0'));
    }

    internal static string Eapi<T>(string path, T payload)
    {
        var json = Serialize(payload);
        var digest = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes($"nobody{path}use{json}md5forencrypt")));
        using var aes = Aes.Create();
        aes.Key = EapiKey;
        return Convert.ToHexString(aes.EncryptEcb(Encoding.UTF8.GetBytes($"{path}-36cd479b6b5-{json}-36cd479b6b5-{digest}"),
            PaddingMode.PKCS7));
    }

    internal static byte[] DecodeEapiResponse(byte[] body)
    {
        var hex = Encoding.ASCII.GetString(body).Trim();
        if (hex.Length == 0 || hex.Length % 2 != 0 || !hex.All(Uri.IsHexDigit)) return body;
        using var aes = Aes.Create();
        aes.Key = EapiKey;
        var decoded = aes.DecryptEcb(Convert.FromHexString(hex), PaddingMode.PKCS7);
        if (!decoded.AsSpan().StartsWith(new byte[] { 0x1f, 0x8b })) return decoded;

        using var gzip = new GZipStream(new MemoryStream(decoded), CompressionMode.Decompress);
        using var plain = new MemoryStream();
        var buffer = new byte[16384];
        int count;
        while ((count = gzip.Read(buffer)) > 0)
        {
            if (plain.Length + count > 8 * 1024 * 1024) throw new InvalidDataException("网易云音乐响应过大");
            plain.Write(buffer, 0, count);
        }
        return plain.ToArray();
    }
}
