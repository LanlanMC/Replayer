using System;
using System.IO;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Replayer.Encoder;
using osu.Game.Scoring;

namespace osu.Game.Rulesets.Replayer.Rendering
{
    public enum RenderPass
    {
        Video,
        Audio
    }

    public class ReplayRenderSession
    {
        public Score Score { get; }
        public WorkingBeatmap WorkingBeatmap { get; }
        public VideoEncoderOptions Options { get; }

        public RenderPass CurrentPass { get; set; } = RenderPass.Video;
        public string TempVideoPath { get; }
        public string TempAudioPath { get; }
        public string TempResultsAudioPath { get; }

        public bool VideoPassCompleted { get; set; }
        public bool AudioPassCompleted { get; set; }
        public bool ResultsAudioRecorded { get; set; }
        public bool Aborted { get; set; }

        /// <summary>
        /// Whether a second pass (Pass 2) is required for audio recording.
        /// Returns true ONLY if a dynamic rate mod (Wind Up, Wind Down, Adaptive Speed) is detected.
        /// Standard replays always use single-pass offline native audio synthesis.
        /// </summary>
        public bool RequiresSecondPassForAudio =>
            !Options.VideoOnly && Score?.ScoreInfo != null && ReplayRenderPipeline.HasDynamicRateMod(Score.ScoreInfo);

        public StreamWriter? DebugLogWriter { get; set; }

        public int GameplayFramesSent { get; set; }
        public double GameplayDurationSeconds => (double)GameplayFramesSent / Math.Max(1, Options.FPS);

        public ReplayRenderSession(Score score, WorkingBeatmap workingBeatmap, VideoEncoderOptions options)
        {
            Score = score;
            WorkingBeatmap = workingBeatmap;
            Options = options;

            TempVideoPath = Path.Combine(Path.GetTempPath(), $"osu_replayer_video_{Guid.NewGuid():N}.mp4");
            TempAudioPath = Path.Combine(Path.GetTempPath(), $"osu_replayer_audio_{Guid.NewGuid():N}.wav");
            TempResultsAudioPath = Path.Combine(Path.GetTempPath(), $"osu_replayer_results_audio_{Guid.NewGuid():N}.wav");
        }

        public ReplayerRenderPlayer CreatePlayer()
        {
            return new ReplayerRenderPlayer(this, CurrentPass);
        }

        public void CloseDebugLog()
        {
            try
            {
                DebugLogWriter?.Flush();
                DebugLogWriter?.Dispose();
            }
            catch
            {
            }
            finally
            {
                DebugLogWriter = null;
            }
        }

        public void Cleanup()
        {
            CloseDebugLog();

            try
            {
                if (File.Exists(TempVideoPath))
                    File.Delete(TempVideoPath);
            }
            catch
            {
            }

            try
            {
                if (File.Exists(TempAudioPath))
                    File.Delete(TempAudioPath);
            }
            catch
            {
            }

            try
            {
                if (File.Exists(TempResultsAudioPath))
                    File.Delete(TempResultsAudioPath);
            }
            catch
            {
            }

            try
            {
                if (!string.IsNullOrEmpty(Options.AudioFilePath) && File.Exists(Options.AudioFilePath))
                    File.Delete(Options.AudioFilePath);
            }
            catch
            {
            }

            try
            {
                if (Aborted && Options.Debug && !string.IsNullOrEmpty(Options.OutputPath))
                {
                    string logPath = Path.ChangeExtension(Options.OutputPath, ".log");

                    if (File.Exists(logPath))
                        File.Delete(logPath);
                }
            }
            catch
            {
            }
        }
    }
}
