using System.Reflection;
using HuayuanPreview.Services;

namespace HuayuanPreview.R2;

internal static class DesktopBuildIdentity
{
    private static readonly Assembly Executable = typeof(DesktopBuildIdentity).Assembly;

    internal static string? CandidateLabel { get; } = Executable.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => attribute.Key == "HuayuanBuildCandidate")?.Value;

    internal static string ShortRevision { get; } = ReadRevision();

    internal static string AboutText => $"当前版本 v{UpdateManager.CurrentVersion} · {ShortRevision} · " +
        (CandidateLabel is { } label ? $"候选 {label}" : "正式");

    private static string ReadRevision()
    {
        var version = Executable.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var separator = version?.LastIndexOf('+') ?? -1;
        if (version is null || separator < 0 || version.Length - separator < 8)
            return "未知提交";

        var revision = version.Substring(separator + 1, 7);
        return revision.All(Uri.IsHexDigit) ? revision.ToLowerInvariant() : "未知提交";
    }
}
