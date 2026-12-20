using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using osu.Framework.Logging;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Replayer.Audio;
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

        private readonly Lock cleanup_lock = new Lock();
        private readonly List<Task> pendingCleanupTasks = new List<Task>();

        internal Task? AudioExtractionTask { get; set; }
        internal Task? AudioSynthesisTask { get; set; }

        internal static string GetTempDirectory()
        {
            string dir = Path.Combine(Path.GetTempPath(), "osu-replayer");
            Directory.CreateDirectory(dir);
            return dir;
        }

        public ReplayRenderSession(Score score, WorkingBeatmap workingBeatmap, VideoEncoderOptions options)
        {
            Score = score;
            WorkingBeatmap = workingBeatmap;
            Options = options;

            string tempDir = GetTempDirectory();
            TempVideoPath = Path.Combine(tempDir, $"osu_replayer_video_{Guid.NewGuid():N}.mp4");
            TempAudioPath = Path.Combine(tempDir, $"osu_replayer_audio_{Guid.NewGuid():N}.wav");
            TempResultsAudioPath = Path.Combine(tempDir, $"osu_replayer_results_audio_{Guid.NewGuid():N}.wav");
        }

        internal void RegisterPendingCleanup(Task cleanupTask)
        {
            if (cleanupTask == null)
                return;

            lock (cleanup_lock)
                pendingCleanupTasks.Add(cleanupTask);
        }

        internal async Task WaitPendingCleanupAsync()
        {
            Task? extractionTask = AudioExtractionTask;
            if (extractionTask != null)
                await awaitSafeAsync(extractionTask, "audio extraction").ConfigureAwait(false);

            Task? synthesisTask = AudioSynthesisTask;
            if (synthesisTask != null)
                await awaitSafeAsync(synthesisTask, "audio synthesis").ConfigureAwait(false);

            while (true)
            {
                Task[] batch;

                lock (cleanup_lock)
                {
                    if (pendingCleanupTasks.Count == 0)
                        break;

                    batch = pendingCleanupTasks.ToArray();
                }

                foreach (Task task in batch)
                    await awaitSafeAsync(task, "pending cleanup").ConfigureAwait(false);

                lock (cleanup_lock)
                {
                    foreach (Task task in batch)
                        pendingCleanupTasks.Remove(task);
                }
            }
        }

        private static async Task awaitSafeAsync(Task task, string label)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Logger.Error(ex, $"Replayer: Background {label} task failed during cleanup.");
            }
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
                OfflineHitsoundCollector.ClearCache();
            }
            catch
            {
            }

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
