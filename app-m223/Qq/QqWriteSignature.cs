using System.Security.Cryptography;
using System.Text;

namespace HuayuanMusic.Provider.Qq;

internal static class QqWriteSignature
{
    private static ReadOnlySpan<int> PrefixIndices => [23, 14, 6, 36, 16, 40, 7, 19];
    private static ReadOnlySpan<int> SuffixIndices => [16, 1, 32, 12, 19, 27, 8, 5];
    private static ReadOnlySpan<byte> Scramble =>
        [89, 39, 179, 150, 218, 82, 58, 252, 177, 52, 186, 123, 120, 64, 242, 133, 143, 161, 121, 179];

    internal static string Create(ReadOnlySpan<byte> body)
    {
        var hash = SHA1.HashData(body);
        var digest = Convert.ToHexString(hash);
        for (var i = 0; i < hash.Length; i++) hash[i] ^= Scramble[i];

        var result = new StringBuilder("zzc");
        AppendDigest(result, digest, PrefixIndices);
        foreach (var c in Convert.ToBase64String(hash))
            if (c is not ('\\' or '/' or '+' or '=')) result.Append(c);
        AppendDigest(result, digest, SuffixIndices);
        return result.ToString().ToLowerInvariant();
    }

    private static void AppendDigest(StringBuilder result, string digest, ReadOnlySpan<int> indices)
    {
        // The protocol includes index 40. The 40-character digest has no character at that index.
        foreach (var index in indices)
            if (index < digest.Length) result.Append(digest[index]);
    }
}
