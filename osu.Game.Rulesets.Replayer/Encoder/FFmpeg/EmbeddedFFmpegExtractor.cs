using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using osu.Framework.Logging;

namespace osu.Game.Rulesets.Replayer.Encoder.FFmpeg
{
    /// <summary>
    /// Manages the embedded native FFmpeg binaries and extracts them to a local cache directory on demand.
    /// This removes any requirement for external FFmpeg installations, system PATH searching, or manual configuration.
    /// </summary>
    public static class EmbeddedFFmpegExtractor
    {
        private const string FFMPEG_RESOURCE_NAME = "osu.Game.Rulesets.Replayer.Resources.Native.ffmpeg-win-x64.zip";
        private const string FFMPEG_VERSION_STAMP = "7.1.1-minimal-lgpl-r3";

        private static readonly string[] required_dlls =
        {
            "avcodec-61.dll",
            "avformat-61.dll",
            "avutil-59.dll",
            "swresample-5.dll",
            "swscale-8.dll",
            "libwinpthread-1.dll"
        };

        private static readonly object extraction_lock = new();
        private static volatile string? cached_extracted_path;
        private static volatile bool dllPathConfigured;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetDllDirectory(string? lpPathName);

        /// <summary>
        /// Configures the Win32 DLL search directory and prepends the directory to the process PATH
        /// so that dependent native libraries (such as libwinpthread-1.dll) are located cleanly by the OS dynamic loader.
        /// </summary>
        internal static void ConfigureDllSearchPath(string path)
        {
            if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(path) || !Directory.Exists(path))
                return;

            try
            {
                SetDllDirectory(path);

                string? currentPath = Environment.GetEnvironmentVariable("PATH");

                if (currentPath == null || !currentPath.Contains(path, StringComparison.OrdinalIgnoreCase))
                {
                    Environment.SetEnvironmentVariable("PATH", path + Path.PathSeparator + currentPath);
                }
            }
            catch (Exception ex)
            {
                log($"Replayer: Failed to configure DLL search directory: {ex.Message}", LogLevel.Debug);
            }
        }

        /// <summary>
        /// Gets the local cache path containing the extracted FFmpeg native libraries.
        /// If not already extracted or if the cached version is outdated/missing files, extracts them from the embedded assembly resources.
        /// </summary>
        /// <returns>The path to the directory containing FFmpeg DLLs, or <c>null</c> if extraction failed.</returns>
        public static string? GetOrExtractFFmpeg()
        {
            if (!OperatingSystem.IsWindows())
                return null;

            string? cached = cached_extracted_path;

            if (!string.IsNullOrEmpty(cached))
            {
                if (!dllPathConfigured)
                {
                    ConfigureDllSearchPath(cached);
                    dllPathConfigured = true;
                }

                return cached;
            }

            lock (extraction_lock)
            {
                cached = cached_extracted_path;

                if (!string.IsNullOrEmpty(cached))
                {
                    if (!dllPathConfigured)
                    {
                        ConfigureDllSearchPath(cached);
                        dllPathConfigured = true;
                    }

                    return cached;
                }

                string targetDir = getTargetExtractionDirectory();

                if (isCacheValid(targetDir))
                {
                    ConfigureDllSearchPath(targetDir);
                    dllPathConfigured = true;
                    cached_extracted_path = targetDir;
                    return targetDir;
                }

                try
                {
                    log("Replayer: Extracting embedded FFmpeg native libraries...", LogLevel.Debug);

                    var assembly = typeof(EmbeddedFFmpegExtractor).Assembly;
                    using var stream = assembly.GetManifestResourceStream(FFMPEG_RESOURCE_NAME);

                    if (stream == null)
                    {
                        log($"Replayer: Embedded resource '{FFMPEG_RESOURCE_NAME}' not found in assembly.", LogLevel.Debug);
                        return null;
                    }

                    if (!Directory.Exists(targetDir))
                        Directory.CreateDirectory(targetDir);

                    using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

                    foreach (var entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name))
                            continue; // Skip directory entries

                        string destinationPath = Path.Combine(targetDir, entry.Name);
                        entry.ExtractToFile(destinationPath, overwrite: true);
                    }

                    string versionFile = Path.Combine(targetDir, ".version");
                    File.WriteAllText(versionFile, FFMPEG_VERSION_STAMP);

                    if (isCacheValid(targetDir))
                    {
                        log($"Replayer: Successfully extracted embedded FFmpeg libraries to '{targetDir}'.", LogLevel.Debug);
                        ConfigureDllSearchPath(targetDir);
                        dllPathConfigured = true;
                        cached_extracted_path = targetDir;
                        return targetDir;
                    }
                    else
                    {
                        log("Replayer: FFmpeg extraction completed but some required libraries are missing.", LogLevel.Debug);
                        return null;
                    }
                }
                catch (Exception ex)
                {
                    log($"Replayer: Failed to extract embedded FFmpeg libraries: {ex.Message}", LogLevel.Debug);
                    return null;
                }
            }
        }

        private static string getTargetExtractionDirectory()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "osu-replayer", "ffmpeg", "win-x64-v7");
        }

        private static bool isCacheValid(string directory)
        {
            if (!Directory.Exists(directory))
                return false;

            string versionFile = Path.Combine(directory, ".version");
            if (!File.Exists(versionFile))
                return false;

            try
            {
                string version = File.ReadAllText(versionFile).Trim();
                if (version != FFMPEG_VERSION_STAMP)
                    return false;
            }
            catch
            {
                return false;
            }

            return required_dlls.All(dll =>
            {
                string dllPath = Path.Combine(directory, dll);
                return File.Exists(dllPath) && new FileInfo(dllPath).Length > 0;
            });
        }

        private static void log(string message, LogLevel level = LogLevel.Debug)
        {
            try
            {
                // outputToListeners: false prevents osu! from forwarding logs to on-screen toast notifications
                Logger.Log(message, LoggingTarget.Runtime, level, outputToListeners: false);
            }
            catch
            {
                // Fallback to console if osu.Framework Logger runtime is uninitialized
                Console.WriteLine($"[{level}] {message}");
            }
        }
    }
}
