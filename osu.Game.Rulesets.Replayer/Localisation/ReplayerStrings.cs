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

        private static string getKey(string key) => $@"{prefix}:{key}";
    }
}
