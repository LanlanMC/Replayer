using System;
using System.Collections.Generic;
using System.Globalization;
using osu.Game.Rulesets.Replayer.Configuration;

namespace osu.Game.Rulesets.Replayer.Encoder
{
    public class VideoEncoderOptions
    {
        public const int DEFAULT_BITRATE_BPS = 10_000_000;
        public const int DEFAULT_MAX_BITRATE_BPS = 20_000_000;
        public const int MIN_BITRATE_BPS = 100_000;
        public const int MAX_BITRATE_BPS = 500_000_000;

        public int Width { get; set; } = 1920;
        public int Height { get; set; } = 1080;
        public int FPS { get; set; } = 60;
        public ReplayerEncoderType EncoderType { get; set; } = ReplayerEncoderType.Auto;
        public ReplayerVideoSettingsMode VideoSettingsMode { get; set; } = ReplayerVideoSettingsMode.Basic;
        public ReplayerRateControlMode RateControlMode { get; set; } = ReplayerRateControlMode.CBR;
        public int CRF { get; set; } = 18;
        public int BitrateBps { get; set; } = DEFAULT_BITRATE_BPS;
        public int MaxBitrateBps { get; set; } = DEFAULT_MAX_BITRATE_BPS;
        public ReplayerVideoProfile Profile { get; set; } = ReplayerVideoProfile.Auto;
        public ReplayerNvencPreset NvencPreset { get; set; } = ReplayerNvencPreset.P4;
        public int QualityVsSpeed { get; set; } = 50;
        public ReplayerVideoTuning Tuning { get; set; } = ReplayerVideoTuning.HighQuality;
        public int GopSeconds { get; set; } = 2;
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
        public bool CursorMotionBlur { get; set; } = false;
        public int CursorMotionBlurDurationMs { get; set; } = 60;
        public double CursorMotionBlurOpacity { get; set; } = 0.2;
        public string? ResultsAudioPath { get; set; }
        public double GameplayDurationSeconds { get; set; }
        public bool Debug { get; set; } = false;
        public Dictionary<string, string> Metadata { get; set; } = new();

        public bool IsAdvancedMode => VideoSettingsMode == ReplayerVideoSettingsMode.Advanced;

        public ReplayerRateControlMode EffectiveRateControlMode =>
            IsAdvancedMode ? RateControlMode : ReplayerRateControlMode.CBR;

        public ReplayerVideoProfile EffectiveProfile =>
            IsAdvancedMode ? Profile : ReplayerVideoProfile.Auto;

        public ReplayerNvencPreset EffectiveNvencPreset =>
            IsAdvancedMode ? NvencPreset : ReplayerNvencPreset.P4;

        public int EffectiveQualityVsSpeed =>
            IsAdvancedMode
                ? IsNvencEncoder(EncoderType) ? NvencPresetToQualityVsSpeed(NvencPreset) : Math.Clamp(QualityVsSpeed, 0, 100)
                : 50;

        public ReplayerVideoTuning EffectiveTuning =>
            IsAdvancedMode ? Tuning : ReplayerVideoTuning.HighQuality;

        public int EffectiveGopSeconds =>
            IsAdvancedMode ? Math.Clamp(GopSeconds, 1, 10) : 2;

        public uint EffectiveGopFrames =>
            (uint)Math.Max(1, FPS * EffectiveGopSeconds);

        public static bool IsNvencEncoder(ReplayerEncoderType encoderType) =>
            encoderType is ReplayerEncoderType.NvencH264 or ReplayerEncoderType.NvencHevc or ReplayerEncoderType.NvencAv1;

        public static bool IsHevcEncoder(ReplayerEncoderType encoderType) =>
            encoderType is ReplayerEncoderType.NvencHevc or ReplayerEncoderType.AmfHevc or ReplayerEncoderType.QsvHevc;

        public static bool IsAv1Encoder(ReplayerEncoderType encoderType) =>
            encoderType is ReplayerEncoderType.NvencAv1 or ReplayerEncoderType.AmfAv1 or ReplayerEncoderType.QsvAv1;

        public static int NvencPresetToQualityVsSpeed(ReplayerNvencPreset preset) => preset switch
        {
            ReplayerNvencPreset.P1 => 0,
            ReplayerNvencPreset.P2 => 17,
            ReplayerNvencPreset.P3 => 33,
            ReplayerNvencPreset.P4 => 50,
            ReplayerNvencPreset.P5 => 67,
            ReplayerNvencPreset.P6 => 83,
            ReplayerNvencPreset.P7 => 100,
            _ => 50
        };

        public static bool UsesTargetBitrate(ReplayerRateControlMode mode) =>
            mode != ReplayerRateControlMode.Quality;

        public static bool UsesMaxBitrate(ReplayerRateControlMode mode) =>
            mode is ReplayerRateControlMode.PeakConstrainedVBR
                or ReplayerRateControlMode.LowDelayVBR
                or ReplayerRateControlMode.GlobalLowDelayVBR;

        public static IReadOnlyList<ReplayerVideoProfile> GetValidProfiles(ReplayerEncoderType encoderType)
        {
            if (IsHevcEncoder(encoderType) || IsAv1Encoder(encoderType))
                return [ReplayerVideoProfile.Auto, ReplayerVideoProfile.Main];

            if (encoderType == ReplayerEncoderType.Auto)
                return [ReplayerVideoProfile.Auto, ReplayerVideoProfile.Main, ReplayerVideoProfile.High];

            // H.264
            return [ReplayerVideoProfile.Auto, ReplayerVideoProfile.Baseline, ReplayerVideoProfile.Main, ReplayerVideoProfile.High];
        }

        public static string? GetPreferredVendor(ReplayerEncoderType encoderType) => encoderType switch
        {
            ReplayerEncoderType.AmfH264 or ReplayerEncoderType.AmfHevc or ReplayerEncoderType.AmfAv1 => "AMD",
            ReplayerEncoderType.NvencH264 or ReplayerEncoderType.NvencHevc or ReplayerEncoderType.NvencAv1 => "NVIDIA",
            ReplayerEncoderType.QsvH264 or ReplayerEncoderType.QsvHevc or ReplayerEncoderType.QsvAv1 => "INTEL",
            _ => null
        };

        public static bool TryParseBitrate(string? input, out int bitrateBps)
        {
            bitrateBps = 0;

            if (string.IsNullOrWhiteSpace(input))
                return false;

            string trimmed = input.Trim();
            if (trimmed.EndsWith("bps", StringComparison.OrdinalIgnoreCase))
                trimmed = trimmed[..^3].Trim();

            double multiplier = 1.0;

            if (trimmed.EndsWith('M') || trimmed.EndsWith('m'))
            {
                multiplier = 1_000_000.0;
                trimmed = trimmed[..^1].Trim();
            }
            else if (trimmed.EndsWith('K') || trimmed.EndsWith('k'))
            {
                multiplier = 1_000.0;
                trimmed = trimmed[..^1].Trim();
            }
            else if (trimmed.EndsWith('G') || trimmed.EndsWith('g'))
            {
                multiplier = 1_000_000_000.0;
                trimmed = trimmed[..^1].Trim();
            }

            if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                || double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
            {
                return false;
            }

            double bps = value * multiplier;
            if (bps < MIN_BITRATE_BPS || bps > MAX_BITRATE_BPS)
                return false;

            bitrateBps = (int)Math.Round(bps);
            return true;
        }

        public static int ParseBitrateOrDefault(string? input, int fallbackBps) =>
            TryParseBitrate(input, out int bps) ? bps : fallbackBps;

        public static string FormatBitrate(int bitrateBps)
        {
            if (bitrateBps >= 1_000_000 && bitrateBps % 1_000_000 == 0)
                return $"{bitrateBps / 1_000_000}M";
            if (bitrateBps >= 1_000 && bitrateBps % 1_000 == 0)
                return $"{bitrateBps / 1_000}k";
            return bitrateBps.ToString(CultureInfo.InvariantCulture);
        }

        public static int EstimateBitrateFromCrf(uint width, uint height, int fps, int crf)
        {
            double baseBitrate = (double)width * height * fps * 0.15;
            double crfFactor = Math.Pow(0.94, crf - 18);
            double target = baseBitrate * crfFactor;
            return (int)Math.Clamp(target, 1_000_000, 100_000_000);
        }
    }
}
