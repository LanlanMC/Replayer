// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Framework.Localisation;

namespace osu.Game.Rulesets.Replayer.Localisation
{
    public static class ReplayerStrings
    {
        private const string prefix = @"osu.Game.Rulesets.Replayer.Resources.Localisation.ReplayerStrings";

        /// <summary>
        /// "Render Video"
        /// </summary>
        public static LocalisableString RenderVideo => new TranslatableString(getKey(@"render_video"), @"Render Video");

        /// <summary>
        /// "Replay Render Settings"
        /// </summary>
        public static LocalisableString SettingsHeader => new TranslatableString(getKey(@"settings_header"), @"Replay Render Settings");

        /// <summary>
        /// "Player: {0}   |   Rank: {1}   |   Accuracy: {2}   |   Mods: {3}"
        /// </summary>
        public static LocalisableString ScoreInfoDetails(string username, string rank, string accuracy, string mods) =>
            new TranslatableString(getKey(@"score_info_details"), @"Player: {0}   |   Rank: {1}   |   Accuracy: {2}   |   Mods: {3}", username, rank, accuracy, mods);

        /// <summary>
        /// "Target Framerate"
        /// </summary>
        public static LocalisableString TargetFramerate => new TranslatableString(getKey(@"target_framerate"), @"Target Framerate");

        /// <summary>
        /// "Video Encoder"
        /// </summary>
        public static LocalisableString VideoEncoder => new TranslatableString(getKey(@"video_encoder"), @"Video Encoder");

        /// <summary>
        /// "Video Quality (CRF: 18 high, 23 standard)"
        /// </summary>
        public static LocalisableString VideoQuality => new TranslatableString(getKey(@"video_quality"), @"Video Quality (CRF: 18 high, 23 standard)");

        /// <summary>
        /// "Video only (no audio)"
        /// </summary>
        public static LocalisableString VideoOnly => new TranslatableString(getKey(@"video_only"), @"Video only (no audio)");

        /// <summary>
        /// "Audio Bitrate"
        /// </summary>
        public static LocalisableString AudioBitrate => new TranslatableString(getKey(@"audio_bitrate"), @"Audio Bitrate (kbps)");

        /// <summary>
        /// "Output Folder"
        /// </summary>
        public static LocalisableString OutputDirectory => new TranslatableString(getKey(@"output_directory"), @"Output Folder");

        /// <summary>
        /// "Select directory"
        /// </summary>
        public static LocalisableString SelectDirectory => new TranslatableString(getKey(@"select_directory"), @"Select directory");

        /// <summary>
        /// "Click to select directory..."
        /// </summary>
        public static LocalisableString SelectDirectoryPlaceholder => new TranslatableString(getKey(@"select_directory_placeholder"), @"Click to select directory...");

        /// <summary>
        /// "FFmpeg Executable Path (leave empty to auto-detect)"
        /// </summary>
        public static LocalisableString FFmpegPath => new TranslatableString(getKey(@"ffmpeg_path"), @"FFmpeg Executable Path (leave empty to auto-detect)");

        /// <summary>
        /// "Show In-Game HUD Elements"
        /// </summary>
        public static LocalisableString ShowHUD => new TranslatableString(getKey(@"show_hud"), @"Show In-Game HUD Elements");

        /// <summary>
        /// "Record Results Screen"
        /// </summary>
        public static LocalisableString RecordResultsScreen => new TranslatableString(getKey(@"record_results_screen"), @"Record Results Screen");

        /// <summary>
        /// "Results Screen Duration (seconds)"
        /// </summary>
        public static LocalisableString ResultsScreenDuration => new TranslatableString(getKey(@"results_screen_duration"), @"Results Screen Duration (seconds)");

        /// <summary>
        /// "Automatically Skip Intro"
        /// </summary>
        public static LocalisableString SkipIntro => new TranslatableString(getKey(@"skip_intro"), @"Automatically Skip Intro");

        /// <summary>
        /// "Debug"
        /// </summary>
        public static LocalisableString Debug => new TranslatableString(getKey(@"debug"), @"Debug");

        /// <summary>
        /// "Continue"
        /// </summary>
        public static LocalisableString ContinueButton => new TranslatableString(getKey(@"continue_button"), @"Continue");

        /// <summary>
        /// "Replay render completed. Saved to {0}"
        /// </summary>
        public static LocalisableString RenderCompletedSavedTo(string filename) =>
            new TranslatableString(getKey(@"render_completed_saved_to"), @"Replay render completed. Saved to {0}", filename);

        /// <summary>
        /// "Replay rendering finished, but output file was not created."
        /// </summary>
        public static LocalisableString RenderFinishedNoFile => new TranslatableString(getKey(@"render_finished_no_file"),
            @"Replay rendering finished, but output file was not created.");

        /// <summary>
        /// "Video merge error: {0}"
        /// </summary>
        public static LocalisableString VideoMergeError(string error) =>
            new TranslatableString(getKey(@"video_merge_error"), @"Video merge error: {0}", error);

        /// <summary>
        /// "Video encoding error: {0}"
        /// </summary>
        public static LocalisableString VideoEncodingError(string error) =>
            new TranslatableString(getKey(@"video_encoding_error"), @"Video encoding error: {0}", error);

        /// <summary>
        /// "FFmpeg executable not found. Please install FFmpeg or set the path in settings."
        /// </summary>
        public static LocalisableString FFmpegNotFound => new TranslatableString(getKey(@"ffmpeg_not_found"),
            @"FFmpeg executable not found. Please install FFmpeg or set the path in settings.");

        /// <summary>
        /// "Unknown beatmap"
        /// </summary>
        public static LocalisableString UnknownBeatmap => new TranslatableString(getKey(@"unknown_beatmap"), @"Unknown beatmap");

        /// <summary>
        /// "Auto (Recommended)"
        /// </summary>
        public static LocalisableString EncoderAuto => new TranslatableString(getKey(@"encoder_auto"), @"Auto (Recommended)");

        /// <summary>
        /// "NVIDIA NVENC H.264"
        /// </summary>
        public static LocalisableString EncoderNvencH264 => new TranslatableString(getKey(@"encoder_nvenc_h264"), @"NVIDIA NVENC H.264");

        /// <summary>
        /// "NVIDIA NVENC HEVC"
        /// </summary>
        public static LocalisableString EncoderNvencHevc => new TranslatableString(getKey(@"encoder_nvenc_hevc"), @"NVIDIA NVENC HEVC");

        /// <summary>
        /// "NVIDIA NVENC AV1"
        /// </summary>
        public static LocalisableString EncoderNvencAv1 => new TranslatableString(getKey(@"encoder_nvenc_av1"), @"NVIDIA NVENC AV1");

        /// <summary>
        /// "AMD AMF H.264"
        /// </summary>
        public static LocalisableString EncoderAmfH264 => new TranslatableString(getKey(@"encoder_amf_h264"), @"AMD AMF H.264");

        /// <summary>
        /// "AMD AMF HEVC"
        /// </summary>
        public static LocalisableString EncoderAmfHevc => new TranslatableString(getKey(@"encoder_amf_hevc"), @"AMD AMF HEVC");

        /// <summary>
        /// "AMD AMF AV1"
        /// </summary>
        public static LocalisableString EncoderAmfAv1 => new TranslatableString(getKey(@"encoder_amf_av1"), @"AMD AMF AV1");

        /// <summary>
        /// "Intel QSV H.264"
        /// </summary>
        public static LocalisableString EncoderQsvH264 => new TranslatableString(getKey(@"encoder_qsv_h264"), @"Intel QSV H.264");

        /// <summary>
        /// "Intel QSV HEVC"
        /// </summary>
        public static LocalisableString EncoderQsvHevc => new TranslatableString(getKey(@"encoder_qsv_hevc"), @"Intel QSV HEVC");

        /// <summary>
        /// "Intel QSV AV1"
        /// </summary>
        public static LocalisableString EncoderQsvAv1 => new TranslatableString(getKey(@"encoder_qsv_av1"), @"Intel QSV AV1");

        /// <summary>
        /// "Hold ESC for 3 seconds to cancel rendering"
        /// </summary>
        public static LocalisableString HoldToCancelRender => new TranslatableString(getKey(@"hold_to_cancel_render"),
            @"Hold ESC for 3 seconds to cancel rendering");

        /// <summary>
        /// "Replay render was cancelled."
        /// </summary>
        public static LocalisableString RenderCancelled => new TranslatableString(getKey(@"render_cancelled"),
            @"Replay render was cancelled.");

        /// <summary>
        /// "Processing offline audio..."
        /// </summary>
        public static LocalisableString ProcessingOfflineAudio => new TranslatableString(getKey(@"processing_offline_audio"),
            @"Processing offline audio...");

        /// <summary>
        /// "Muxing video and audio..."
        /// </summary>
        public static LocalisableString MuxingVideoAndAudio => new TranslatableString(getKey(@"muxing_video_and_audio"),
            @"Muxing video and audio...");

        /// <summary>
        /// "Video"
        /// </summary>
        public static LocalisableString SectionVideo => new TranslatableString(getKey(@"section_video"), @"Video");

        /// <summary>
        /// "Audio"
        /// </summary>
        public static LocalisableString SectionAudio => new TranslatableString(getKey(@"section_audio"), @"Audio");

        /// <summary>
        /// "Display & Results"
        /// </summary>
        public static LocalisableString SectionDisplayAndResults => new TranslatableString(getKey(@"section_display_and_results"), @"Display & Results");

        /// <summary>
        /// "Output & Advanced"
        /// </summary>
        public static LocalisableString SectionOutputAndAdvanced => new TranslatableString(getKey(@"section_output_and_advanced"), @"Output & Advanced");

        /// <summary>
        /// "Start Render"
        /// </summary>
        public static LocalisableString StartRender => new TranslatableString(getKey(@"start_render"), @"Start Render");

        public static LocalisableString VideoSettingsMode => new TranslatableString(getKey(@"video_settings_mode"), @"Settings Mode");
        public static LocalisableString VideoSettingsModeBasic => new TranslatableString(getKey(@"video_settings_mode_basic"), @"Basic");
        public static LocalisableString VideoSettingsModeAdvanced => new TranslatableString(getKey(@"video_settings_mode_advanced"), @"Advanced");

        public static LocalisableString RateControl => new TranslatableString(getKey(@"rate_control"), @"Rate Control");
        public static LocalisableString RateControlCBR => new TranslatableString(getKey(@"rate_control_cbr"), @"CBR (Constant Bitrate)");
        public static LocalisableString RateControlPeakConstrainedVBR => new TranslatableString(getKey(@"rate_control_peak_vbr"), @"Peak-Constrained VBR");
        public static LocalisableString RateControlUnconstrainedVBR => new TranslatableString(getKey(@"rate_control_unconstrained_vbr"), @"Unconstrained VBR");
        public static LocalisableString RateControlQuality => new TranslatableString(getKey(@"rate_control_quality"), @"Quality (CQP / QP)");
        public static LocalisableString RateControlLowDelayVBR => new TranslatableString(getKey(@"rate_control_low_delay_vbr"), @"Low-Delay VBR");
        public static LocalisableString RateControlGlobalVBR => new TranslatableString(getKey(@"rate_control_global_vbr"), @"Global VBR");
        public static LocalisableString RateControlGlobalLowDelayVBR => new TranslatableString(getKey(@"rate_control_global_low_delay_vbr"), @"Global Low-Delay VBR");

        public static LocalisableString RateControlCBRTooltip => new TranslatableString(getKey(@"rate_control_cbr_tooltip"),
            @"Maintains a fixed bitrate throughout for predictable file size, though complex backgrounds or dense hit-object scenes may lose quality.");

        public static LocalisableString RateControlPeakConstrainedVBRTooltip => new TranslatableString(getKey(@"rate_control_peak_vbr_tooltip"),
            @"Dynamically adjusts bitrate to scene complexity while capping peaks at Max Bitrate; balances quality and file size.");

        public static LocalisableString RateControlUnconstrainedVBRTooltip => new TranslatableString(getKey(@"rate_control_unconstrained_vbr_tooltip"),
            @"Adjusts bitrate freely around the target average with no peak cap; offers more consistent quality with less predictable size.");

        public static LocalisableString RateControlQualityTooltip => new TranslatableString(getKey(@"rate_control_quality_tooltip"),
            @"Encodes at a fixed quality with variable bitrate; recommended for consistent quality, though file size varies.");

        public static LocalisableString RateControlLowDelayVBRTooltip => new TranslatableString(getKey(@"rate_control_low_delay_vbr_tooltip"),
            @"Uses a smaller rate-control buffer to minimize latency with a peak cap; rarely needed for offline replay rendering.");

        public static LocalisableString RateControlGlobalVBRTooltip => new TranslatableString(getKey(@"rate_control_global_vbr_tooltip"),
            @"Allocates variable bitrate over a longer window for global balance across the video; behavior depends on the GPU driver.");

        public static LocalisableString RateControlGlobalLowDelayVBRTooltip => new TranslatableString(getKey(@"rate_control_global_low_delay_vbr_tooltip"),
            @"Combines global bitrate allocation with a low-latency buffer and peak cap; only useful when specifically required.");

        public static LocalisableString EstimatedFileSize(string sizeText) => new TranslatableString(getKey(@"estimated_file_size"), @"Estimated size: {0}", sizeText);
        public static LocalisableString EstimatedFileSizeUnknown => new TranslatableString(getKey(@"estimated_file_size_unknown"), @"Cannot estimate");

        public static LocalisableString VideoBitrate => new TranslatableString(getKey(@"video_bitrate"), @"Bitrate (e.g. 10M, 15000k)");
        public static LocalisableString VideoMaxBitrate => new TranslatableString(getKey(@"video_max_bitrate"), @"Max Bitrate (e.g. 20M, 25000k)");
        public static LocalisableString BitratePlaceholder => new TranslatableString(getKey(@"bitrate_placeholder"), @"e.g. 10M / 15000k / 10000000");

        public static LocalisableString BitrateInvalidWarning(string fallback) =>
            new TranslatableString(getKey(@"bitrate_invalid_warning"), @"Invalid bitrate format (supported: 100k - 500M, e.g. 10M or 15000k). Reverted to {0}.", fallback);

        public static LocalisableString VideoProfile => new TranslatableString(getKey(@"video_profile"), @"Profile");
        public static LocalisableString ProfileAuto => new TranslatableString(getKey(@"profile_auto"), @"Auto");
        public static LocalisableString ProfileBaseline => new TranslatableString(getKey(@"profile_baseline"), @"Baseline");
        public static LocalisableString ProfileMain => new TranslatableString(getKey(@"profile_main"), @"Main");
        public static LocalisableString ProfileHigh => new TranslatableString(getKey(@"profile_high"), @"High");

        public static LocalisableString VideoPreset => new TranslatableString(getKey(@"video_preset"), @"Preset");
        public static LocalisableString PresetP1 => new TranslatableString(getKey(@"preset_p1"), @"P1 (Fastest)");
        public static LocalisableString PresetP2 => new TranslatableString(getKey(@"preset_p2"), @"P2 (Faster)");
        public static LocalisableString PresetP3 => new TranslatableString(getKey(@"preset_p3"), @"P3 (Fast)");
        public static LocalisableString PresetP4 => new TranslatableString(getKey(@"preset_p4"), @"P4 (Medium)");
        public static LocalisableString PresetP5 => new TranslatableString(getKey(@"preset_p5"), @"P5 (Slow)");
        public static LocalisableString PresetP6 => new TranslatableString(getKey(@"preset_p6"), @"P6 (Slower)");
        public static LocalisableString PresetP7 => new TranslatableString(getKey(@"preset_p7"), @"P7 (Best Quality)");
        public static LocalisableString QualityVsSpeed => new TranslatableString(getKey(@"quality_vs_speed"), @"Quality vs Speed (0 fast, 100 quality)");

        public static LocalisableString VideoTuning => new TranslatableString(getKey(@"video_tuning"), @"Tuning");
        public static LocalisableString TuningHighQuality => new TranslatableString(getKey(@"tuning_high_quality"), @"High Quality");
        public static LocalisableString TuningLowLatency => new TranslatableString(getKey(@"tuning_low_latency"), @"Low Latency");
        public static LocalisableString TuningUltraLowLatency => new TranslatableString(getKey(@"tuning_ultra_low_latency"), @"Ultra Low Latency");

        public static LocalisableString GopInterval => new TranslatableString(getKey(@"gop_interval"), @"Keyframe Interval / GOP (seconds)");

        public static LocalisableString ProbingEncoderCapabilities => new TranslatableString(getKey(@"probing_encoder_capabilities"), @"Detecting encoder capabilities...");

        public static LocalisableString UnsupportedCapabilitiesNotice(string items) =>
            new TranslatableString(getKey(@"unsupported_capabilities_notice"), @"Current hardware encoder does not report support for: {0}. Unsupported options are disabled or filtered.", items);

        public static LocalisableString CapabilityProbeFallbackNotice =>
            new TranslatableString(getKey(@"capability_probe_fallback_notice"), @"Could not query MFT capabilities for this encoder; showing default options.");

        public static LocalisableString CapabilityRateControlUnenumerated => new TranslatableString(getKey(@"cap_rc_unenumerated"), @"rate control list");
        public static LocalisableString CapabilityQualityQp => new TranslatableString(getKey(@"cap_quality_qp"), @"Quality/QP");
        public static LocalisableString CapabilityMaxBitrate => new TranslatableString(getKey(@"cap_max_bitrate"), @"Max Bitrate");
        public static LocalisableString CapabilityQualityVsSpeed => new TranslatableString(getKey(@"cap_qvs"), @"Preset / Quality vs Speed");
        public static LocalisableString CapabilityGop => new TranslatableString(getKey(@"cap_gop"), @"GOP Interval");
        public static LocalisableString CapabilityTuning => new TranslatableString(getKey(@"cap_tuning"), @"Tuning");
        public static LocalisableString CapabilityCodecApi => new TranslatableString(getKey(@"cap_codec_api"), @"ICodecAPI");

        public static LocalisableString CursorMotionBlur => new TranslatableString(getKey(@"cursor_motion_blur"), @"Cursor Motion Blur (Legacy Skins)");
        public static LocalisableString CursorMotionBlurDuration => new TranslatableString(getKey(@"cursor_motion_blur_duration"), @"Motion Blur Duration (ms)");
        public static LocalisableString CursorMotionBlurOpacity => new TranslatableString(getKey(@"cursor_motion_blur_opacity"), @"Motion Blur Intensity");

        private static string getKey(string key) => $@"{prefix}:{key}";
    }
}
