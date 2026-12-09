using System.Reflection;

namespace PeerCast.Nova.Network.Pcp;

internal static class PcpNovaUserAgent
{
    private const string FallbackVersion = "0.5.2";

    public static string Default { get; } = $"PeerCastNova/{ResolveProductVersion()}";

    internal static string ResolveProductVersion(Assembly? assembly = null)
    {
        var target = assembly ?? typeof(PcpNovaUserAgent).Assembly;
        var informational = target
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plusIndex = informational.IndexOf('+');
            var trimmed = (plusIndex >= 0 ? informational[..plusIndex] : informational).Trim();
            if (!string.IsNullOrWhiteSpace(trimmed))
            {
                return trimmed;
            }
        }

        var version = target.GetName().Version;
        if (version is not null)
        {
            return $"{Math.Max(0, version.Major)}.{Math.Max(0, version.Minor)}.{Math.Max(0, version.Build)}";
        }

        return FallbackVersion;
    }
}
