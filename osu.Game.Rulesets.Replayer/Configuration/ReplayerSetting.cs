using osu.Framework.Localisation;
using osu.Game.Rulesets.Replayer.Localisation;

namespace osu.Game.Rulesets.Replayer.Configuration
{
    public enum ReplayerSetting
    {
        FFmpegPath,
        OutputDirectory,
        Framerate,
        VideoEncoder,
        VideoSettingsMode,
        VideoRateControl,
        VideoCRF,
        VideoBitrate,
        VideoMaxBitrate,
        VideoProfile,
        VideoNvencPreset,
        VideoQualityVsSpeed,
        VideoTuning,
        VideoGopSeconds,
        VideoOnly,
        AudioBitrate,
        ShowHUD,
        BackgroundDim,
        RecordResultsScreen,
        ResultsScreenDuration,
        SkipIntro,
        CursorMotionBlur,
        CursorMotionBlurDurationMs,
        CursorMotionBlurOpacity,
        Debug
    }

    public enum ReplayerVideoSettingsMode
    {
        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.VideoSettingsModeBasic))]
        Basic,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.VideoSettingsModeAdvanced))]
        Advanced
    }

    /// <summary>
    /// Rate control modes matching Windows Media Foundation <c>eAVEncCommonRateControlMode</c>.
    /// Values intentionally match the native enum values for direct mapping.
    /// </summary>
    public enum ReplayerRateControlMode
    {
        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.RateControlCBR))]
        CBR = 0,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.RateControlPeakConstrainedVBR))]
        PeakConstrainedVBR = 1,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.RateControlUnconstrainedVBR))]
        UnconstrainedVBR = 2,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.RateControlQuality))]
        Quality = 3,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.RateControlLowDelayVBR))]
        LowDelayVBR = 4,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.RateControlGlobalVBR))]
        GlobalVBR = 5,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.RateControlGlobalLowDelayVBR))]
        GlobalLowDelayVBR = 6
    }

    public enum ReplayerVideoProfile
    {
        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.ProfileAuto))]
        Auto,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.ProfileBaseline))]
        Baseline,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.ProfileMain))]
        Main,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.ProfileHigh))]
        High
    }

    public enum ReplayerNvencPreset
    {
        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.PresetP1))]
        P1,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.PresetP2))]
        P2,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.PresetP3))]
        P3,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.PresetP4))]
        P4,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.PresetP5))]
        P5,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.PresetP6))]
        P6,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.PresetP7))]
        P7
    }

    public enum ReplayerVideoTuning
    {
        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.TuningHighQuality))]
        HighQuality,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.TuningLowLatency))]
        LowLatency,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.TuningUltraLowLatency))]
        UltraLowLatency
    }

    public enum ReplayerEncoderType
    {
        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.EncoderAuto))]
        Auto,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.EncoderNvencH264))]
        NvencH264,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.EncoderNvencHevc))]
        NvencHevc,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.EncoderNvencAv1))]
        NvencAv1,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.EncoderAmfH264))]
        AmfH264,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.EncoderAmfHevc))]
        AmfHevc,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.EncoderAmfAv1))]
        AmfAv1,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.EncoderQsvH264))]
        QsvH264,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.EncoderQsvHevc))]
        QsvHevc,

        [LocalisableDescription(typeof(ReplayerStrings), nameof(ReplayerStrings.EncoderQsvAv1))]
        QsvAv1
    }
}
