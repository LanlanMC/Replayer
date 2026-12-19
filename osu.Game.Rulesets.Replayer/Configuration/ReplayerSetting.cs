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
        VideoCRF,
        VideoOnly,
        AudioBitrate,
        ShowHUD,
        BackgroundDim,
        RecordResultsScreen,
        ResultsScreenDuration,
        SkipIntro,
        Debug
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
