using System.Reflection;

namespace sWinShortcuts.Utilities;

// Reads back the version stamp baked in at compile time: sWinShortcuts.csproj emits
// AssemblyInformationalVersionAttribute ("X.Y.Z" for release builds, "X.Y.Z-dev" for local/CI
// builds) and a dev-only BuildDate metadata attribute.
internal static class BuildInfo
{
    private const string FallbackVersion = "0.0.0-dev";

    public static string Version { get; } = LoadInformationalVersion();

    public static bool IsDevBuild { get; } = IsDevelopmentVersion(Version);

    // Dev-only compile timestamp; the csproj only emits BuildDate when IsReleaseBuild != true.
    // The runtime gate here is the second layer: a release build never exposes a date even if a
    // BuildDate attribute ever leaked into its binary, keeping the release label at "vX.Y.Z".
    public static string Date { get; } =
        IsDevBuild ? LoadMetadata("BuildDate", string.Empty) : string.Empty;

    public static string DisplayLabel => Date.Length == 0
        ? $"v{Version}"
        : $"v{Version} — {Date}";

    internal static bool IsDevelopmentVersion(string? version)
        => string.IsNullOrWhiteSpace(version) || version.Contains('-', StringComparison.Ordinal);

    private static string LoadInformationalVersion()
    {
        var attribute = typeof(BuildInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>();

        var value = attribute?.InformationalVersion;
        return string.IsNullOrWhiteSpace(value) ? FallbackVersion : value.Trim();
    }

    private static string LoadMetadata(string key, string fallback)
    {
        var attribute = typeof(BuildInfo).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key);

        return string.IsNullOrWhiteSpace(attribute?.Value) ? fallback : attribute.Value!;
    }
}
