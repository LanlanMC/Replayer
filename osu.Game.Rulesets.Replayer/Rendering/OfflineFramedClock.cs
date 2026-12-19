using System;
using osu.Framework.Timing;

namespace osu.Game.Rulesets.Replayer.Rendering
{
    /// <summary>
    /// A deterministic frame-based clock for offline rendering.
    /// Steps time smoothly when requested, and ensures ElapsedFrameTime remains
    /// strictly consistent throughout the frame lifecycle rather than prematurely zeroing out.
    /// </summary>
    public class OfflineFramedClock : FramedClock, IFrameBasedClock
    {
        private double? nextStepTime;

        public new double ElapsedFrameTime => CurrentTime - LastFrameTime;

        double IFrameBasedClock.ElapsedFrameTime => ElapsedFrameTime;

        public OfflineFramedClock(IClock source, double initialTime = 0)
            : base(source)
        {
            CurrentTime = initialTime;
            LastFrameTime = initialTime;
        }

        public void StepTo(double time)
        {
            LastFrameTime = CurrentTime;
            CurrentTime = time;
            nextStepTime = null;
        }

        public void SeekTo(double time)
        {
            if (Math.Abs(time - CurrentTime) > 0.0001)
            {
                LastFrameTime = CurrentTime;
                CurrentTime = time;
            }

            nextStepTime = null;
        }

        public void Hold()
        {
            LastFrameTime = CurrentTime;
            nextStepTime = null;
        }

        public override void ProcessFrame()
        {
            if (nextStepTime != null)
            {
                LastFrameTime = CurrentTime;
                CurrentTime = nextStepTime.Value;
                nextStepTime = null;
            }
            // Preserve CurrentTime, LastFrameTime, and ElapsedFrameTime when nextStepTime is null,
            // preventing FramedBeatmapClock.Update() from zeroing out elapsed time.
        }
    }
}
