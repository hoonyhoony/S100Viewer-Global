using System.Globalization;
using System.IO;
using System.Text;

namespace S100Viewer.Global.App;

internal sealed record S101Settings(
    string? FeatureCatalogue = null,
    string? PortrayalCatalogue = null,
    string? SingleChart = null,
    string? BaseSource = null,
    string? UpdateSource = null,
    string? Permit = null,
    string? PermitSignature = null,
    string? TrustRoot = null,
    string? OemModule = null,
    bool Protected = false);

internal sealed record GlobeViewSettings(
    double Longitude = 126.0,
    double Latitude = 35.0,
    double Distance = 3.6,
    double? InitialDisplayScale = null,
    uint DisplayMode = 0,
    bool PreparedCacheEnabled = true,
    uint PreparedCacheMaxMiB = 2048,
    string? PreparedCacheDirectory = null)
{
    public const double MinimumDistance = 1.000005;
    public const double MaximumDistance = 12;
    public const double LatitudeLimit = 89.9;

    internal static string DefaultPreparedCacheDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "S100Viewer-Global",
            "NEXORA.PreparedCache");

    internal string EffectivePreparedCacheDirectory =>
        string.IsNullOrWhiteSpace(PreparedCacheDirectory)
            ? DefaultPreparedCacheDirectory
            : PreparedCacheDirectory;
}

internal sealed record GlobalSettings(S101Settings S101, GlobeViewSettings Viewer)
{
    internal const string FileName = "S100Viewer-Global.settings";
    internal const string TemplateName = "S100Viewer-Global.default.settings";
    internal static GlobalSettings Defaults { get; } = new(new(), new());

    internal static GlobalSettings LoadForStartup(string directory)
    {
        string file = Path.Combine(directory, FileName);
        if (!File.Exists(file))
            File.Copy(Path.Combine(directory, TemplateName), file, overwrite: false);

        return Read(file);
    }

    internal static GlobalSettings Read(string file)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(file))!;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string section = "";
        int lineNumber = 0;
        foreach (string raw in File.ReadLines(file, new UTF8Encoding(false, true)))
        {
            lineNumber++;
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';')
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim().ToUpperInvariant();
                continue;
            }

            if (section is not ("S101" or "VIEWER"))
                continue;

            int separator = line.IndexOf('=');
            if (separator < 1)
                throw new FormatException($"설정 {lineNumber}행에 키와 값이 필요합니다.");

            string key = $"{section}/{line[..separator].Trim()}";
            if (!values.TryAdd(key, line[(separator + 1)..].Trim()))
                throw new FormatException($"설정 {lineNumber}행의 키가 중복됩니다.");
        }

        string? LocalPath(string key)
        {
            if (!values.TryGetValue($"S101/{key}", out string? value) || value.Length == 0)
                return null;

            bool IsNetworkOrDevice(string path) =>
                path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal);

            if (IsNetworkOrDevice(value) || value.Contains("://", StringComparison.Ordinal) ||
                (Path.IsPathRooted(value) && !Path.IsPathFullyQualified(value)))
                throw new FormatException($"{key}에는 로컬 절대 경로 또는 설정 기준 상대 경로를 지정하세요.");

            return Path.GetFullPath(value, directory);
        }

        bool protectedData = false;
        if (values.TryGetValue("S101/S101_protected", out string? protection) &&
            !bool.TryParse(protection, out protectedData))
            throw new FormatException("S101_protected는 true 또는 false여야 합니다.");

        double Number(string key, double fallback, double min, double max)
        {
            if (!values.TryGetValue($"Viewer/{key}", out string? value) || value.Length == 0)
                return fallback;

            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
                || !double.IsFinite(parsed) || parsed < min || parsed > max)
                throw new FormatException($"{key}는 {min}부터 {max} 사이의 유한한 값이어야 합니다.");

            return parsed;
        }

        double? OptionalNumber(string key, double min, double max)
        {
            if (!values.TryGetValue($"Viewer/{key}", out string? value) || value.Length == 0)
                return null;

            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
                || !double.IsFinite(parsed) || parsed < min || parsed > max)
                throw new FormatException($"{key}는 {min}부터 {max} 사이의 유한한 값이어야 합니다.");

            return parsed;
        }

        bool ViewerBool(string key, bool fallback)
        {
            if (!values.TryGetValue($"Viewer/{key}", out string? value) || value.Length == 0)
                return fallback;
            if (!bool.TryParse(value, out bool parsed))
                throw new FormatException($"{key}는 true 또는 false여야 합니다.");
            return parsed;
        }

        string? ViewerLocalPath(string key)
        {
            if (!values.TryGetValue($"Viewer/{key}", out string? value) || value.Length == 0)
                return null;
            if (value.StartsWith(@"\\", StringComparison.Ordinal) || value.StartsWith("//", StringComparison.Ordinal) ||
                value.Contains("://", StringComparison.Ordinal) ||
                (Path.IsPathRooted(value) && !Path.IsPathFullyQualified(value)))
                throw new FormatException($"{key}에는 로컬 절대 경로 또는 설정 기준 상대 경로를 지정하세요.");
            return Path.GetFullPath(value, directory);
        }

        double? initialDisplayScale = OptionalNumber("view_display_scale", 100.0, 50_000_000.0);
        uint displayMode = (uint)Math.Round(Number("display_mode", Defaults.Viewer.DisplayMode, 0, 2));
        bool cacheEnabled = ViewerBool("prepared_cache_enabled", Defaults.Viewer.PreparedCacheEnabled);
        uint cacheMaxMiB = (uint)Math.Round(Number("prepared_cache_maximum_mebibytes", Defaults.Viewer.PreparedCacheMaxMiB, 1, 4096));
        string? cacheDir = ViewerLocalPath("prepared_cache_directory");

        return new GlobalSettings(
            new S101Settings(
                LocalPath("S101_feature_catalogue"), LocalPath("S101_portrayal_catalogue"),
                LocalPath("S101_chart"), LocalPath("S101_data_root"), LocalPath("S101_update_data_root"),
                LocalPath("S101_permit"), LocalPath("S101_permit_signature"), LocalPath("part15_trust_root"),
                LocalPath("S101_oem_module"), protectedData),
            new GlobeViewSettings(
                Number("view_center_longitude", Defaults.Viewer.Longitude, -180, 180),
                Number("view_center_latitude", Defaults.Viewer.Latitude,
                    -GlobeViewSettings.LatitudeLimit, GlobeViewSettings.LatitudeLimit),
                Number("globe_camera_distance", Defaults.Viewer.Distance,
                    GlobeViewSettings.MinimumDistance, GlobeViewSettings.MaximumDistance),
                initialDisplayScale,
                displayMode,
                cacheEnabled,
                cacheMaxMiB,
                cacheDir));
    }
}
