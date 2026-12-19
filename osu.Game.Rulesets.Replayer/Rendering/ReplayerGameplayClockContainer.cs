using System;
using System.Reflection;
using osu.Framework.Audio;
using osu.Framework.Logging;
using osu.Framework.Timing;
using osu.Game.Beatmaps;
using osu.Game.Screens.Play;

namespace osu.Game.Rulesets.Replayer.Rendering
{
    /// <summary>
    /// A master gameplay clock container that switches to an offline steppable clock source for rendering.
    /// </summary>
    public partial class ReplayerGameplayClockContainer : MasterGameplayClockContainer
    {
        public readonly OfflineSteppableTrack OfflineTrack;
        private readonly WorkingBeatmap workingBeatmap;
        private OfflineFramedClock? offlineFramedClock;

        public FramedBeatmapClock BeatmapClock => GameplayClock;

        public bool IsOffline => offlineFramedClock != null;

        public ReplayerGameplayClockContainer(WorkingBeatmap working, double gameplayStartTime)
            : base(working, gameplayStartTime)
        {
            workingBeatmap = working;
            OfflineTrack = new OfflineSteppableTrack(working.Track?.Length ?? 600000);

            try
            {
                workingBeatmap.Track?.Stop();
            }
            catch
            {
            }
        }

        public void SwitchToOffline(double initialTime, double playbackRate = 1.0)
        {
            if (offlineFramedClock != null)
                return;

            // Stop the real hardware audio track so no sound is emitted during video pass
            try
            {
                workingBeatmap.Track.Stop();
            }
            catch
            {
            }

            try
            {
                var prop = typeof(MasterGameplayClockContainer).GetProperty("ShouldValidatePlaybackRate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                prop?.SetValue(this, false);
            }
            catch
            {
            }

            OfflineTrack.BindAdjustments(AdjustmentsFromMods);
            OfflineTrack.AddAdjustment(AdjustableProperty.Frequency, UserPlaybackRate);
            if (Math.Abs(playbackRate - 1.0) > 0.001)
                OfflineTrack.SetRate(playbackRate);
            OfflineTrack.StepTime = initialTime;
            OfflineTrack.Start();

            ChangeSource(OfflineTrack);

            try
            {
                offlineFramedClock = new OfflineFramedClock(OfflineTrack, initialTime);
                offlineFramedClock.ProcessFrame();

                var finalClockField = typeof(FramedBeatmapClock).GetField("finalClockSource", BindingFlags.Instance | BindingFlags.NonPublic);
                finalClockField?.SetValue(GameplayClock, offlineFramedClock);

                var initialSeekField = typeof(FramedBeatmapClock).GetField("initialSeek", BindingFlags.Instance | BindingFlags.NonPublic);
                initialSeekField?.SetValue(GameplayClock, null);
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed setting deterministic finalClockSource: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }
        }

        public void AdvanceTo(double targetTime)
        {
            OfflineTrack.StepTime = targetTime;
            offlineFramedClock?.StepTo(targetTime);
        }

        public void StepTo(double time)
        {
            OfflineTrack.StepTime = time;
            offlineFramedClock?.StepTo(time);
        }

        public void SeekToFrameTime(double time)
        {
            OfflineTrack.Seek(time);
            offlineFramedClock?.SeekTo(time);

            try
            {
                var decoupledField = typeof(FramedBeatmapClock).GetField("decoupledTrack", BindingFlags.Instance | BindingFlags.NonPublic);

                if (decoupledField?.GetValue(GameplayClock) is DecouplingFramedClock decoupled)
                {
                    decoupled.Seek(time);
                }
            }
            catch
            {
            }
        }

        public void Hold()
        {
            offlineFramedClock?.Hold();
        }

        protected override void Dispose(bool isDisposing)
        {
            base.Dispose(isDisposing);

            try
            {
                workingBeatmap.Track.Volume.Value = 1.0;
                workingBeatmap.Track.Seek(0);
            }
            catch
            {
            }

            try
            {
                OfflineTrack.Dispose();
            }
            catch
            {
            }
        }
    }
}
