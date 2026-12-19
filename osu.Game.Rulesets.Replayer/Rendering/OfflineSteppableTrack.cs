using System;
using System.Threading.Tasks;
using osu.Framework.Audio.Track;

namespace osu.Game.Rulesets.Replayer.Rendering
{
    /// <summary>
    /// A virtual track whose playback time is controlled discretely for offline, frame-by-frame rendering.
    /// Does not produce sound output or rely on hardware audio timers.
    /// </summary>
    public class OfflineSteppableTrack : Track
    {
        private bool isRunning;
        private double? customRate;

        public double StepTime { get; set; }

        public override double CurrentTime => StepTime;

        public override bool IsRunning => isRunning;

        public override bool IsDummyDevice => true;

        public void SetRate(double rate) => customRate = rate;

        public override double Rate => customRate ?? base.Rate;

        public OfflineSteppableTrack(double length, string name = "offline")
            : base(name)
        {
            Length = Math.Max(0, length);
        }

        public override void Reset()
        {
            base.Reset();
            isRunning = false;
            StepTime = 0;
        }

        public override void Start()
        {
            isRunning = true;
        }

        public override void Stop()
        {
            isRunning = false;
        }

        public override bool Seek(double seek)
        {
            StepTime = seek;
            return true;
        }

        public override Task<bool> SeekAsync(double seek) => Task.FromResult(Seek(seek));

        public override Task StartAsync()
        {
            Start();
            return Task.CompletedTask;
        }

        public override Task StopAsync()
        {
            Stop();
            return Task.CompletedTask;
        }
    }
}
