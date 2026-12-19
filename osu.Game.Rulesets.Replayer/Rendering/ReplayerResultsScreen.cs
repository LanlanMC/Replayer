// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using osu.Framework.Allocation;
using osu.Framework.Audio;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Framework.Screens;
using osu.Framework.Timing;
using osu.Game.Graphics;
using osu.Game.Overlays;
using osu.Game.Rulesets.Replayer.Audio;
using osu.Game.Rulesets.Replayer.Encoder;
using osu.Game.Rulesets.Replayer.Encoder.FFmpeg;
using osu.Game.Rulesets.Replayer.Patches;
using osu.Game.Scoring;
using osu.Game.Screens.Ranking;

namespace osu.Game.Rulesets.Replayer.Rendering
{
    public partial class ReplayerResultsScreen : SoloResultsScreen
    {
        private readonly ReplayRenderSession session;
        private readonly RenderPass pass;
        private readonly VideoEncoderOptions options;

        private IVideoEncoder? videoEncoder;
        private FFmpegMp4Writer? mp4Writer;
        private AudioRecorder? audioRecorder;
        private AudioManager? audioManager;
        private AudioRecorder? resultsAudioRecorder;
        private Stopwatch? realTimer;
        private int totalFramesSent;
        private StreamWriter? debugLogWriter;
        private FrameIndicator? frameIndicator;

        private readonly OfflineFramedClock? resultsClock;
        private readonly int targetTotalResultsFrames;
        private int resultsFramesSent;
        private double currentTargetFrameTime;
        private volatile bool framePendingCapture;
        private bool isRecording;
        private bool hasCompleted;
        private bool hasExited;

        public override bool CursorVisible => false;
        protected override OverlayActivation InitialOverlayActivationMode => OverlayActivation.Disabled;

        [Resolved]
        private GameHost host { get; set; } = null!;

        public ReplayerResultsScreen(
            ReplayRenderSession session,
            RenderPass pass,
            IVideoEncoder? videoEncoder,
            FFmpegMp4Writer? mp4Writer,
            AudioRecorder? audioRecorder,
            int totalFramesSent,
            StreamWriter? debugLogWriter)
            : base(session.Score.ScoreInfo)
        {
            this.session = session;
            this.pass = pass;
            options = session.Options;
            this.videoEncoder = videoEncoder;
            this.mp4Writer = mp4Writer;
            this.audioRecorder = audioRecorder;
            this.totalFramesSent = totalFramesSent;
            this.debugLogWriter = debugLogWriter ?? session.DebugLogWriter;

            AllowWatchingReplay = false;
            AllowRetry = false;

            int durationSec = Math.Max(1, options.ResultsScreenDuration);
            int fps = Math.Max(1, options.FPS);
            targetTotalResultsFrames = durationSec * fps;

            if (pass == RenderPass.Video)
            {
                if (videoEncoder != null && mp4Writer != null)
                {
                    var writer = mp4Writer;
                    videoEncoder.OnPacketEncoded = (naluSpan, frameIdx, isKey) =>
                    {
                        writer.WriteVideoPacket(naluSpan, frameIdx, isKey);
                    };
                }

                resultsClock = new OfflineFramedClock(new ManualClock(), 0);
                Clock = resultsClock;
                ProcessCustomClock = false;
            }
        }

        [BackgroundDependencyLoader]
        private void load(AudioManager audioManager)
        {
            this.audioManager = audioManager;
            AddInternal(new RenderInputBlocker(abortRender, () => hasCompleted)
            {
                RelativeSizeAxes = Axes.Both,
                Depth = float.MinValue
            });
        }

        public override void OnEntering(ScreenTransitionEvent e)
        {
            base.OnEntering(e);

            setupBackground();

            if (pass == RenderPass.Video)
            {
                GameHostSwapPatch.OnBeforeSwap = onBeforeSwap;
            }
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            setupBackground();

            if (pass == RenderPass.Video)
            {
                if (!session.RequiresSecondPassForAudio && options.RecordResultsScreen && audioManager != null)
                {
                    try
                    {
                        resultsAudioRecorder = new AudioRecorder(audioManager, session.TempResultsAudioPath);
                        resultsAudioRecorder.Start();
                        Logger.Log($"Replayer: Results screen audio recorder started (single-pass): {session.TempResultsAudioPath}",
                            LoggingTarget.Runtime, LogLevel.Debug);
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"Replayer: Failed to start results audio recorder: {ex.Message}",
                            LoggingTarget.Runtime, LogLevel.Error);
                    }
                }

                realTimer = Stopwatch.StartNew();
                resultsClock?.ProcessFrame();
                isRecording = true;
                currentTargetFrameTime = 0;

                if (options.Debug)
                {
                    double videoFrameDurationMs = 1000.0 / Math.Max(1, options.FPS);
                    frameIndicator = new FrameIndicator(options.FPS);
                    AddInternal(frameIndicator);
                    frameIndicator.UpdateFrame(totalFramesSent, 0, videoFrameDurationMs);
                }

                framePendingCapture = true;
            }
            else if (pass == RenderPass.Audio)
            {
                isRecording = true;
                double durationMs = Math.Max(1, options.ResultsScreenDuration) * 1000.0;
                Scheduler.AddDelayed(finishAudioPass, durationMs);
            }
        }

        private void setupBackground()
        {
            try
            {
                ApplyToBackground(b =>
                {
                    b.IgnoreUserSettings.Value = false;
                    b.StoryboardReplacesBackground.Value = false;
                    b.DimWhenUserSettingsIgnored.Value = 0;
                    b.BlurAmount.Value = 10;
                    b.FadeColour(OsuColour.Gray(0.5f));
                    b.FinishTransforms(true);
                });
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed to setup results background: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }
        }

        public override bool UpdateSubTree()
        {
            if (!isRecording || pass != RenderPass.Video || hasCompleted)
                return base.UpdateSubTree();

            if (framePendingCapture)
            {
                resultsClock?.Hold();
                return base.UpdateSubTree();
            }

            if (resultsClock == null)
                return base.UpdateSubTree();

            double videoFrameDurationMs = 1000.0 / Math.Max(1, options.FPS);

            if (resultsAudioRecorder != null && realTimer != null)
            {
                double nextTargetFrameTime = currentTargetFrameTime + videoFrameDurationMs;

                if (realTimer.Elapsed.TotalMilliseconds < nextTargetFrameTime)
                {
                    resultsClock?.Hold();
                    return base.UpdateSubTree();
                }
            }

            currentTargetFrameTime += videoFrameDurationMs;
            resultsClock.StepTo(currentTargetFrameTime);
            frameIndicator?.UpdateFrame(totalFramesSent, currentTargetFrameTime, videoFrameDurationMs);

            if (!base.UpdateSubTree())
                return false;

            framePendingCapture = true;
            return true;
        }

        private void onBeforeSwap(GameHost gameHost)
        {
            if (!isRecording || pass != RenderPass.Video || videoEncoder == null)
                return;

            if (!framePendingCapture)
                return;

            try
            {
                var veldridDevice = gameHost.Renderer is Renderer r && ReplayerRenderPlayer.GetVeldridDevice != null
                    ? ReplayerRenderPlayer.GetVeldridDevice(r)
                    : null;
                var colorTargets = veldridDevice?.SwapchainFramebuffer?.ColorTargets;

                if (colorTargets != null && colorTargets.Count > 0 && ReplayerRenderPlayer.GetDeviceTexture != null)
                {
                    var swapchainTex = colorTargets[0].Target;

                    if (swapchainTex != null)
                    {
                        var d3d11Tex = ReplayerRenderPlayer.GetDeviceTexture(swapchainTex);

                        if (d3d11Tex != null && videoEncoder != null)
                        {
                            videoEncoder.EncodeFrame(d3d11Tex, totalFramesSent);

                            if (debugLogWriter != null)
                            {
                                debugLogWriter.WriteLine($"Results: {currentTargetFrameTime:F1}");
                            }

                            totalFramesSent++;
                            resultsFramesSent++;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed to encode results frame {totalFramesSent}: {ex}", LoggingTarget.Runtime, LogLevel.Debug);
            }
            finally
            {
                framePendingCapture = false;
            }

            if (resultsFramesSent >= targetTotalResultsFrames)
            {
                finishVideoPass();
            }
        }

        private void finishVideoPass()
        {
            if (hasCompleted)
                return;

            hasCompleted = true;
            isRecording = false;

            closeDebugLog();
            framePendingCapture = false;

            closeDebugLog();

            GameHostSwapPatch.ResetAndWait();

            Task.Run(async () =>
            {
                try
                {
                    if (resultsAudioRecorder != null)
                    {
                        await resultsAudioRecorder.StopAsync().ConfigureAwait(false);

                        if (resultsAudioRecorder.BytesRecorded > 44)
                        {
                            session.ResultsAudioRecorded = true;
                            Logger.Log($"Replayer: Results screen audio pass completed. Temp audio saved: {session.TempResultsAudioPath} ({resultsAudioRecorder.BytesRecorded} bytes)",
                                LoggingTarget.Runtime, LogLevel.Debug);
                        }

                        resultsAudioRecorder.Dispose();
                        resultsAudioRecorder = null;
                    }

                    lock (GameHostSwapPatch.SwapLock)
                    {
                        videoEncoder?.Flush();
                        videoEncoder?.Dispose();
                        videoEncoder = null;
                        mp4Writer?.Dispose();
                        mp4Writer = null;
                    }

                    session.VideoPassCompleted = true;
                    Logger.Log($"Replayer: Video pass completed (including results screen). Temp video saved: {session.TempVideoPath}");
                }
                catch (Exception ex)
                {
                    Logger.Log($"Replayer: Error during results video encoding completion: {ex.Message}", LoggingTarget.Runtime, LogLevel.Error);
                    session.Aborted = true;
                }

                safeExit();
            });
        }

        private void finishAudioPass()
        {
            if (hasCompleted)
                return;

            hasCompleted = true;
            isRecording = false;

            closeDebugLog();

            Task.Run(async () =>
            {
                try
                {
                    if (audioRecorder != null)
                    {
                        await audioRecorder.StopAsync().ConfigureAwait(false);

                        if (audioRecorder.BytesRecorded > 44)
                        {
                            session.AudioPassCompleted = true;
                            Logger.Log($"Replayer: Audio pass completed (including results screen). Temp audio saved: {session.TempAudioPath} ({audioRecorder.BytesRecorded} bytes)",
                                LoggingTarget.Runtime, LogLevel.Debug);
                        }

                        audioRecorder.Dispose();
                        audioRecorder = null;
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log($"Replayer: Error stopping audio recorder in results screen: {ex.Message}", LoggingTarget.Runtime, LogLevel.Error);
                    session.Aborted = true;
                }

                safeExit();
            });
        }

        private void safeExit()
        {
            if (hasExited)
                return;

            hasExited = true;

            host.UpdateThread.Scheduler.Add(() =>
            {
                try
                {
                    Clock = host.UpdateThread.Clock;
                    ProcessCustomClock = true;
                    FinishTransforms(true);

                    if (this.IsCurrentScreen())
                    {
                        this.Exit();
                    }
                    else
                    {
                        try
                        {
                            this.MakeCurrent();
                            this.Exit();
                        }
                        catch
                        {
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log($"Replayer: Failed to exit results screen: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
                }
            });
        }

        private void abortRender()
        {
            if (hasCompleted && !isRecording)
            {
                safeExit();
                return;
            }

            session.Aborted = true;
            isRecording = false;
            hasCompleted = true;
            framePendingCapture = false;

            closeDebugLog();

            if (options.Debug && !string.IsNullOrEmpty(options.OutputPath))
            {
                try
                {
                    string logPath = Path.ChangeExtension(options.OutputPath, ".log");

                    if (File.Exists(logPath))
                        File.Delete(logPath);
                }
                catch
                {
                }
            }

            GameHostSwapPatch.ResetAndWait();

            try
            {
                lock (GameHostSwapPatch.SwapLock)
                {
                    videoEncoder?.Dispose();
                    videoEncoder = null;
                    mp4Writer?.Dispose();
                    mp4Writer = null;
                }
            }
            catch { }

            try
            {
                audioRecorder?.Dispose();
                audioRecorder = null;
            }
            catch { }

            try
            {
                resultsAudioRecorder?.Dispose();
                resultsAudioRecorder = null;
            }
            catch { }

            safeExit();
        }

        public override bool OnExiting(ScreenExitEvent e)
        {
            Clock = host.UpdateThread.Clock;
            ProcessCustomClock = true;
            FinishTransforms(true);

            closeDebugLog();

            GameHostSwapPatch.ResetAndWait();

            try
            {
                lock (GameHostSwapPatch.SwapLock)
                {
                    videoEncoder?.Dispose();
                    videoEncoder = null;
                    mp4Writer?.Dispose();
                    mp4Writer = null;
                }
            }
            catch { }

            try
            {
                audioRecorder?.Dispose();
                audioRecorder = null;
            }
            catch { }

            try
            {
                resultsAudioRecorder?.Dispose();
                resultsAudioRecorder = null;
            }
            catch { }

            return base.OnExiting(e);
        }

        protected override Task<ScoreInfo[]> FetchScores() => Task.FromResult(Array.Empty<ScoreInfo>());

        public override bool OnBackButton()
        {
            abortRender();
            return true;
        }

        protected override void Dispose(bool isDisposing)
        {
            base.Dispose(isDisposing);

            closeDebugLog();

            isRecording = false;
            framePendingCapture = false;
            GameHostSwapPatch.ResetAndWait();

            try
            {
                lock (GameHostSwapPatch.SwapLock)
                {
                    videoEncoder?.Dispose();
                    videoEncoder = null;
                    mp4Writer?.Dispose();
                    mp4Writer = null;
                }
            }
            catch { }

            try
            {
                audioRecorder?.Dispose();
                audioRecorder = null;
            }
            catch { }

            try
            {
                resultsAudioRecorder?.Dispose();
                resultsAudioRecorder = null;
            }
            catch { }
        }

        private void closeDebugLog()
        {
            try
            {
                debugLogWriter?.Flush();
                debugLogWriter?.Dispose();
            }
            catch
            {
            }
            finally
            {
                debugLogWriter = null;
                session.CloseDebugLog();
            }
        }
    }
}
