using System;
using System.Globalization;
using System.Reflection;

namespace userdata
{
    internal static class AppVersion
    {
        public static string Current { get; } = ReadCurrentVersion();
        public static Version Parsed { get; } = ParseSemVer(Current) ?? new Version(0, 0, 0);
        public static int LegacyVersionCode { get; } = ToLegacyCode(Parsed);
        public static string Display => "v" + Current;

        public static Version ParseSemVer(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            string normalized = text.Trim().TrimStart('v', 'V');
            string[] parts = normalized.Split('.');
            if (parts.Length != 3)
                return null;

            if (!TryParsePart(parts[0], out int major) ||
                !TryParsePart(parts[1], out int minor) ||
                !TryParsePart(parts[2], out int patch))
                return null;

            return new Version(major, minor, patch);
        }

        // Derives a monotonic integer from SemVer MAJOR.MINOR.PATCH for backwards compatibility
        // with legacy clients (PVN <= 81) that compare update.json.version as an integer.
        public static int ToLegacyCode(Version version)
        {
            if (version == null)
                return 0;

            int minor = Math.Min(Math.Max(version.Minor, 0), 999);
            int patch = Math.Min(Math.Max(version.Build, 0), 999);
            return checked(version.Major * 1000000 + minor * 1000 + patch);
        }

        private static bool TryParsePart(string part, out int value)
        {
            value = 0;
            if (string.IsNullOrEmpty(part) || (part.Length > 1 && part[0] == '0'))
                return false;

            return int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        private static string ReadCurrentVersion()
        {
            var assembly = Assembly.GetExecutingAssembly();
            var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            var parsed = ParseSemVer(info);
            if (parsed != null)
                return $"{parsed.Major}.{parsed.Minor}.{parsed.Build}";

            var ver = assembly.GetName().Version;
            return ver != null ? $"{ver.Major}.{ver.Minor}.{Math.Max(ver.Build, 0)}" : "0.0.0";
        }
    }
}
