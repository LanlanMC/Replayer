// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.IO;
using osu.Framework.Allocation;
using osu.Framework.Configuration;
using osu.Framework.Logging;
using osu.Framework.Platform;

namespace osu.Game.Rulesets.Replayer.Configuration
{
    public class ReplayerConfigManager : IniConfigManager<ReplayerSetting>
    {
        protected override string Filename => "replayer.ini";

        public ReplayerConfigManager(Storage storage)
            : base(storage)
        {
        }

        protected override void InitialiseDefaults()
        {
            base.InitialiseDefaults();

            string defaultExportDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                "osu! Replays"
            );

            SetDefault(ReplayerSetting.FFmpegPath, string.Empty);
            SetDefault(ReplayerSetting.OutputDirectory, defaultExportDir);
            SetDefault(ReplayerSetting.Framerate, 60, 15, 240);
            SetDefault(ReplayerSetting.VideoEncoder, ReplayerEncoderType.Auto);
            SetDefault(ReplayerSetting.VideoSettingsMode, ReplayerVideoSettingsMode.Basic);
            SetDefault(ReplayerSetting.VideoRateControl, ReplayerRateControlMode.CBR);
            SetDefault(ReplayerSetting.VideoCRF, 18, 0, 51);
            SetDefault(ReplayerSetting.VideoBitrate, "10M");
            SetDefault(ReplayerSetting.VideoMaxBitrate, "20M");
            SetDefault(ReplayerSetting.VideoProfile, ReplayerVideoProfile.Auto);
            SetDefault(ReplayerSetting.VideoNvencPreset, ReplayerNvencPreset.P4);
            SetDefault(ReplayerSetting.VideoQualityVsSpeed, 50, 0, 100);
            SetDefault(ReplayerSetting.VideoTuning, ReplayerVideoTuning.HighQuality);
            SetDefault(ReplayerSetting.VideoGopSeconds, 2, 1, 10);
            SetDefault(ReplayerSetting.VideoOnly, false);
            SetDefault(ReplayerSetting.AudioBitrate, 320, 64, 320);
            SetDefault(ReplayerSetting.ShowHUD, true);
            SetDefault(ReplayerSetting.BackgroundDim, 0.8, 0.0, 1.0, 0.05);
            SetDefault(ReplayerSetting.RecordResultsScreen, false);
            SetDefault(ReplayerSetting.ResultsScreenDuration, 5, 3, 10);
            SetDefault(ReplayerSetting.SkipIntro, false);
            SetDefault(ReplayerSetting.CursorMotionBlur, false);
            SetDefault(ReplayerSetting.CursorMotionBlurDurationMs, 60, 8, 250);
            SetDefault(ReplayerSetting.CursorMotionBlurOpacity, 0.2, 0.0, 1.0, 0.01);
            SetDefault(ReplayerSetting.Debug, false);
        }
    }

    public static class ReplayerConfig
    {
        private static readonly object config_lock = new object();
        private static ReplayerConfigManager? manager { get; set; }

        public static ReplayerConfigManager GetOrCreateManager(IReadOnlyDependencyContainer? dependencies = null)
        {
            if (manager != null)
                return manager;

            lock (config_lock)
            {
                if (manager != null)
                    return manager;

                try
                {
                    var storage = dependencies?.Get<Storage>()?.GetStorageForDirectory("replayer")
                                  ?? new NativeStorage(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "osu-replayer"));

                    manager = new ReplayerConfigManager(storage);
                    return manager;
                }
                catch (Exception ex)
                {
                    Logger.Log($"Replayer: Failed to initialize IniConfigManager: {ex.Message}", LoggingTarget.Runtime, LogLevel.Error);

                    var fallbackStorage = new NativeStorage(Path.Combine(Path.GetTempPath(), "osu-replayer"));
                    manager = new ReplayerConfigManager(fallbackStorage);
                    return manager;
                }
            }
        }

        public static T Get<T>(ReplayerSetting setting, T fallback)
        {
            try
            {
                var m = GetOrCreateManager();
                return m.Get<T>(setting);
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: failed to read setting {setting}: {ex.Message}", level: LogLevel.Debug);
                return fallback;
            }
        }
    }
}
