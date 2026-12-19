using System.Collections.Generic;
using osu.Game.Rulesets.Replayer.Configuration;

namespace osu.Game.Rulesets.Replayer.Encoder
{
    public class VideoEncoderOptions
    {
        public int Width { get; set; } = 1920;
        public int Height { get; set; } = 1080;
        public int FPS { get; set; } = 60;
        public ReplayerEncoderType EncoderType { get; set; } = ReplayerEncoderType.Auto;
        public int CRF { get; set; } = 18;
        public bool VideoOnly { get; set; } = false;
        public int AudioBitrate { get; set; } = 192;
        public string FFmpegPath { get; set; } = string.Empty;
        public string OutputPath { get; set; } = string.Empty;
        public string? AudioFilePath { get; set; }
        public double StartCaptureTime { get; set; } = 0;
        public double AudioPlaybackRate { get; set; } = 1.0;
        public bool AdjustPitch { get; set; } = false;
        public bool AudioPreprocessed { get; set; } = false;
        public double BackgroundDim { get; set; } = 0.8;
        public bool RecordResultsScreen { get; set; } = false;
        public int ResultsScreenDuration { get; set; } = 5;
        public bool SkipIntro { get; set; } = false;
        public string? ResultsAudioPath { get; set; }
        public double GameplayDurationSeconds { get; set; }
        public bool Debug { get; set; } = false;
        public Dictionary<string, string> Metadata { get; set; } = new();
    }
}
