using PeerCast.Nova.Foundation.Configuration;

namespace PeerCast.Nova.Foundation.Tests;

public sealed class NovaAppDataPathsTests
{
    [Fact]
    public void PrimaryAndLegacyDirectories_ResolveUnderLocalApplicationDataRoot()
    {
        var root = NovaAppDataPaths.GetLocalApplicationDataRoot();
        Assert.False(string.IsNullOrWhiteSpace(root));
        Assert.True(Path.IsPathFullyQualified(root));

        var primary = NovaAppDataPaths.GetPrimaryDataDirectory();
        Assert.Equal(Path.Combine(root, NovaAppDataPaths.PrimaryDirectoryName), primary);

        var legacy = NovaAppDataPaths.GetLegacySettingsDirectory();
        Assert.Equal(Path.Combine(root, "PeerCast", "Nova"), legacy);
    }

    [Fact]
    public void SettingsAndLogPaths_ResolveConsistentFileLocations()
    {
        var primary = NovaAppDataPaths.GetPrimaryDataDirectory();
        Assert.Equal(Path.Combine(primary, "custom.json"), NovaAppDataPaths.GetPrimaryFilePath("custom.json"));
        Assert.Equal(Path.Combine(primary, "settings.json"), NovaAppDataPaths.GetDefaultSettingsFilePath());
        Assert.Equal(
            Path.Combine(NovaAppDataPaths.GetLegacySettingsDirectory(), "settings.json"),
            NovaAppDataPaths.GetLegacySettingsFilePath());

        var logsDir = NovaAppDataPaths.GetLogsDirectory();
        Assert.Equal(Path.Combine(primary, "logs"), logsDir);
        Assert.Equal(Path.Combine(logsDir, "nova.log"), NovaAppDataPaths.GetDefaultLogFilePath());
    }
}
