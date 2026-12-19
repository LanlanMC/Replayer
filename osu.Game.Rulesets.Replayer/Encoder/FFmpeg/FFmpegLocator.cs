namespace osu.Game.Rulesets.Replayer.Encoder.FFmpeg
{
    /// <summary>
    /// Utility class for locating FFmpeg native libraries from embedded assembly resources.
    /// External process-based encoding and system environment/local path searching have been removed.
    /// </summary>
    public static class FFmpegLocator
    {
        /// <summary>
        /// Locates the native FFmpeg dynamic libraries extracted from embedded resources.
        /// </summary>
        /// <returns>The path to the directory containing FFmpeg DLLs, or <c>null</c> if extraction failed.</returns>
        public static string? DetectFFmpegPath(string? customPath = null)
        {
            return EmbeddedFFmpegExtractor.GetOrExtractFFmpeg();
        }
    }
}
