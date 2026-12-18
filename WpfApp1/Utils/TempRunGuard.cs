using System;
using System.Collections.Generic;
using System.IO;

namespace OPL_WpfApp.Utils
{
    /// <summary>
    /// 检测程序是否在临时目录中运行（通常是未解压就直接打开压缩包里的 exe）。
    /// 本程序的配置、日志与更新都写在同目录 bin\ 下，在临时目录运行必然丢数据，
    /// 因此启动时应拦截并提示用户先解压。对应 issue #16。
    /// </summary>
    internal static class TempRunGuard
    {
        public static bool IsRunningFromTempDirectory()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            foreach (string tempDir in GetTempDirectories())
            {
                if (IsPathUnderDirectory(baseDir, tempDir))
                    return true;
            }
            return false;
        }

        internal static bool IsPathUnderDirectory(string path, string directory)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(directory))
                return false;

            string normalizedPath = Normalize(path);
            string normalizedDir = Normalize(directory);
            return normalizedPath.StartsWith(normalizedDir, StringComparison.OrdinalIgnoreCase);
        }

        private static string Normalize(string path)
        {
            // 补尾部分隔符，避免 C:\Temp2 被误判为 C:\Temp 的子目录。
            return Path.GetFullPath(path)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
        }

        private static IEnumerable<string> GetTempDirectories()
        {
            // GetTempPath 已含 TMP/TEMP 环境变量；再补两个常见位置，
            // 覆盖用户改过 TEMP、或提权后 temp 路径不同的情况。
            string[] candidates =
            {
                Path.GetTempPath(),
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Temp"),
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    "Temp"),
            };

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string candidate in candidates)
            {
                if (!string.IsNullOrEmpty(candidate) && seen.Add(candidate))
                    yield return candidate;
            }
        }
    }
}
