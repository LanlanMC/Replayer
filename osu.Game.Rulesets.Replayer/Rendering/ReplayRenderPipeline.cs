using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Graphics.Containers;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Framework.Screens;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Extensions;
using osu.Game.Online.API;
using osu.Game.Overlays;
using osu.Game.Overlays.Notifications;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Replayer.Configuration;
using osu.Game.Rulesets.Replayer.Encoder;
using osu.Game.Rulesets.Replayer.Encoder.FFmpeg;
using osu.Game.Rulesets.Replayer.Localisation;
using osu.Game.Rulesets.Replayer.UI;
using osu.Game.Scoring;
using osu.Game.Screens.Select;

namespace osu.Game.Rulesets.Replayer.Rendering
{
    public static class ReplayRenderPipeline
    {
        private static readonly PropertyInfo? game_host_prop =
            typeof(Framework.Game).GetProperty("Host", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static readonly ConcurrentDictionary<string, Type?> type_name_cache = new(StringComparer.Ordinal);
        private static readonly Lock ruleset_scan_lock = new();
        private static Dictionary<string, Type>? scanned_rulesets_by_short_name;
        private static Dictionary<int, Type>? scanned_rulesets_by_online_id;

        public static Ruleset? GetRulesetInstance(RulesetInfo? rulesetInfo, RulesetStore? rulesetStore = null)
        {
            if (rulesetInfo == null)
                return null;

            if (rulesetStore != null)
            {
                var available = rulesetStore.GetRuleset(rulesetInfo.ShortName)
                                ?? rulesetStore.GetRuleset(rulesetInfo.OnlineID);

                if (available != null && available.Available)
                {
                    try
                    {
                        return available.CreateInstance();
                    }
                    catch { }
                }
            }

            if (rulesetInfo.Available)
            {
                try
                {
                    return rulesetInfo.CreateInstance();
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(rulesetInfo.InstantiationInfo))
            {
                try
                {
                    var type = type_name_cache.GetOrAdd(rulesetInfo.InstantiationInfo, static name => Type.GetType(name));
                    if (type != null && Activator.CreateInstance(type) is Ruleset instance)
                        return instance;
                }
                catch { }
            }

            string shortName = rulesetInfo.ShortName?.ToLowerInvariant() ?? string.Empty;
            int onlineId = rulesetInfo.OnlineID;

            string[] candidateTypeNames = (shortName, onlineId) switch
            {
                ("osu", _) or (_, 0) => new[]
                {
                    "osu.Game.Rulesets.Osu.OsuRuleset, osu.Game.Rulesets.Osu",
                    "osu.Game.Rulesets.Osu.OsuRuleset, osu.Game"
                },
                ("taiko", _) or (_, 1) => new[]
                {
                    "osu.Game.Rulesets.Taiko.TaikoRuleset, osu.Game.Rulesets.Taiko",
                    "osu.Game.Rulesets.Taiko.TaikoRuleset, osu.Game"
                },
                ("fruits" or "catch", _) or (_, 2) => new[]
                {
                    "osu.Game.Rulesets.Catch.CatchRuleset, osu.Game.Rulesets.Catch",
                    "osu.Game.Rulesets.Catch.CatchRuleset, osu.Game"
                },
                ("mania", _) or (_, 3) => new[]
                {
                    "osu.Game.Rulesets.Mania.ManiaRuleset, osu.Game.Rulesets.Mania",
                    "osu.Game.Rulesets.Mania.ManiaRuleset, osu.Game"
                },
                _ => Array.Empty<string>()
            };

            foreach (string typeName in candidateTypeNames)
            {
                try
                {
                    var type = type_name_cache.GetOrAdd(typeName, static name => Type.GetType(name));
                    if (type != null && Activator.CreateInstance(type) is Ruleset instance)
                        return instance;
                }
                catch { }
            }

            ensureRulesetAssembliesScanned();

            Type? matchedType = null;

            if (!string.IsNullOrEmpty(shortName))
                scanned_rulesets_by_short_name?.TryGetValue(shortName, out matchedType);

            if (matchedType == null)
                scanned_rulesets_by_online_id?.TryGetValue(onlineId, out matchedType);

            if (matchedType != null)
            {
                try
                {
                    if (Activator.CreateInstance(matchedType) is Ruleset instance)
                        return instance;
                }
                catch { }
            }

            return null;
        }

        private static void ensureRulesetAssembliesScanned()
        {
            if (Volatile.Read(ref scanned_rulesets_by_short_name) != null)
                return;

            lock (ruleset_scan_lock)
            {
                if (scanned_rulesets_by_short_name != null)
                    return;

                var byShortName = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
                var byOnlineId = new Dictionary<int, Type>();

                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm.FullName?.StartsWith("osu.Game.Rulesets.", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        try
                        {
                            foreach (var type in asm.GetExportedTypes())
                            {
                                if (typeof(Ruleset).IsAssignableFrom(type) && !type.IsAbstract)
                                {
                                    try
                                    {
                                        if (Activator.CreateInstance(type) is Ruleset instance)
                                        {
                                            if (!string.IsNullOrEmpty(instance.ShortName))
                                                byShortName.TryAdd(instance.ShortName, type);

                                            byOnlineId.TryAdd(instance.RulesetInfo.OnlineID, type);
                                        }
                                    }
                                    catch { }
                                }
                            }
                        }
                        catch { }
                    }
                }

                scanned_rulesets_by_online_id = byOnlineId;
                Volatile.Write(ref scanned_rulesets_by_short_name, byShortName);
            }
        }

        public static void EnsureScoreResolved(Score score, RulesetStore? rulesetStore)
        {
            if (score.ScoreInfo == null)
                return;

            if (score.ScoreInfo.IsManaged)
                score.ScoreInfo = score.ScoreInfo.DeepClone();

            var rulesetInstance = GetRulesetInstance(score.ScoreInfo.Ruleset, rulesetStore);

            if (rulesetInstance != null)
            {
                score.ScoreInfo.Ruleset = rulesetInstance.RulesetInfo;
            }

            try
            {
                if (rulesetInstance != null)
                {
                    if (score.ScoreInfo.Mods.Length == 0 && score.ScoreInfo.APIMods.Length > 0)
                    {
                        score.ScoreInfo.Mods = score.ScoreInfo.APIMods.Select(m => m.ToMod(rulesetInstance)).ToArray();
                    }
                    else if (score.ScoreInfo.Mods.Length > 0 && score.ScoreInfo.APIMods.Length == 0)
                    {
                        score.ScoreInfo.APIMods = score.ScoreInfo.Mods.Select(m => new APIMod(m)).ToArray();
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed resolving mods for score: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }
        }

        public static double CalculatePlaybackRate(ScoreInfo scoreInfo)
        {
            double playbackRate = 1.0;

            try
            {
                if (scoreInfo.Mods.Length > 0)
                {
                    foreach (var mod in scoreInfo.Mods)
                    {
                        if (mod is ModRateAdjust rateAdjust)
                            playbackRate *= rateAdjust.SpeedChange.Value;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Could not read Mods for playback rate: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }

            if (Math.Abs(playbackRate - 1.0) < 0.001 && scoreInfo.APIMods.Length > 0)
            {
                foreach (var apiMod in scoreInfo.APIMods)
                {
                    if (apiMod.Settings.TryGetValue("speed_change", out object? speedObj))
                    {
                        try
                        {
                            double speed = Convert.ToDouble(speedObj, CultureInfo.InvariantCulture);

                            if (speed > 0)
                            {
                                playbackRate *= speed;
                                continue;
                            }
                        }
                        catch
                        {
                        }
                    }

                    if (apiMod.Acronym == "DT" || apiMod.Acronym == "NC")
                        playbackRate *= 1.5;
                    else if (apiMod.Acronym == "HT" || apiMod.Acronym == "DC")
                        playbackRate *= 0.75;
                }
            }

            return playbackRate;
        }

        public static bool ShouldAdjustPitch(ScoreInfo scoreInfo)
        {
            try
            {
                if (scoreInfo.Mods.Length > 0)
                {
                    foreach (var mod in scoreInfo.Mods)
                    {
                        if (mod is ModNightcore || mod is ModDaycore)
                            return true;

                        if (mod is ModDoubleTime dt)
                            return dt.AdjustPitch.Value;

                        if (mod is ModHalfTime ht)
                            return ht.AdjustPitch.Value;

                        var prop = mod.GetType().GetProperty("AdjustPitch", BindingFlags.Instance | BindingFlags.Public);

                        if (prop != null)
                        {
                            if (prop.GetValue(mod) is BindableBool b)
                                return b.Value;
                            if (prop.GetValue(mod) is bool val)
                                return val;
                        }
                    }
                }

                if (scoreInfo.APIMods.Length > 0)
                {
                    foreach (var apiMod in scoreInfo.APIMods)
                    {
                        if (apiMod.Acronym == "NC" || apiMod.Acronym == "DC")
                            return true;

                        if (apiMod.Settings.TryGetValue("adjust_pitch", out object? pitchObj))
                        {
                            try
                            {
                                if (pitchObj is bool b)
                                    return b;
                                if (bool.TryParse(pitchObj?.ToString(), out bool parsed))
                                    return parsed;
                            }
                            catch
                            {
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed checking AdjustPitch: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }

            return false;
        }

        public static string FormatModsText(ScoreInfo scoreInfo)
        {
            try
            {
                if (scoreInfo.Ruleset.Available && scoreInfo.Mods.Length > 0)
                {
                    var list = new List<string>();

                    foreach (var mod in scoreInfo.Mods)
                    {
                        if (mod is ModRateAdjust rateAdjust && Math.Abs(rateAdjust.SpeedChange.Value - 1.0) > 0.001)
                            list.Add($"{mod.Acronym} ({rateAdjust.SpeedChange.Value:0.##}x)");
                        else if (mod is ModTimeRamp timeRamp)
                            list.Add($"{mod.Acronym} ({timeRamp.InitialRate.Value:0.##}x-{timeRamp.FinalRate.Value:0.##}x)");
                        else if (mod is ModAdaptiveSpeed adaptiveSpeed)
                            list.Add($"{mod.Acronym} ({adaptiveSpeed.InitialRate.Value:0.##}x~)");
                        else
                            list.Add(mod.Acronym);
                    }

                    return list.Count > 0 ? string.Join(", ", list) : "None";
                }
            }
            catch
            {
            }

            if (scoreInfo.APIMods.Length > 0)
                return string.Join(", ", scoreInfo.APIMods.Select(m => m.Acronym));

            return "None";
        }

        public static bool HasDynamicRateMod(ScoreInfo scoreInfo)
        {
            try
            {
                if (scoreInfo.Mods.Length > 0)
                {
                    if (scoreInfo.Mods.Any(m => m is ModTimeRamp or ModAdaptiveSpeed))
                        return true;
                }
            }
            catch
            {
            }

            if (scoreInfo.APIMods.Length > 0)
            {
                if (scoreInfo.APIMods.Any(m => m.Acronym is "WU" or "WD" or "AS"))
                    return true;
            }

            return false;
        }

        public static void RequestRender(ScoreInfo scoreInfo, CompositeDrawable contextDrawable)
        {
            var dependencies = contextDrawable.Dependencies;
            var scoreManager = dependencies.Get<ScoreManager>();
            var beatmapManager = dependencies.Get<BeatmapManager>();
            var rulesetStore = dependencies.Get<RulesetStore>();
            var game = dependencies.Get<OsuGame>();
            var host = dependencies.Get<GameHost>();
            var notificationOverlay = dependencies.Get<INotificationOverlay>();

            if (scoreManager == null || beatmapManager == null)
            {
                notificationOverlay?.Post(new SimpleErrorNotification
                {
                    Text = "Could not resolve required dependencies for replay rendering."
                });
                return;
            }

            RequestRender(scoreInfo, scoreManager, beatmapManager, game, host, notificationOverlay, rulesetStore);
        }

        public static void RequestRender(
            ScoreInfo scoreInfo,
            ScoreManager scoreManager,
            BeatmapManager beatmapManager,
            OsuGame? game,
            INotificationOverlay? notificationOverlay)
        {
            RequestRender(scoreInfo, scoreManager, beatmapManager, game, null, notificationOverlay, game?.Dependencies.Get<RulesetStore>());
        }

        public static void RequestRender(
            ScoreInfo scoreInfo,
            ScoreManager scoreManager,
            BeatmapManager beatmapManager,
            OsuGame? game,
            GameHost? host,
            INotificationOverlay? notificationOverlay,
            RulesetStore? rulesetStore = null)
        {
            Task.Run(() => CleanupStaleTempFiles());

            Task.Run(() =>
            {
                try
                {
                    var databasedScore = scoreManager.Query(s => s.ID == scoreInfo.ID);
                    var score = databasedScore != null
                        ? scoreManager.GetScore(databasedScore)
                        : scoreManager.GetScore(scoreInfo);

                    if (score == null)
                    {
                        notificationOverlay?.Post(new SimpleErrorNotification
                        {
                            Text = "Could not find replay score in the database."
                        });
                        return;
                    }

                    if (score.ScoreInfo.IsManaged)
                        score.ScoreInfo = score.ScoreInfo.DeepClone();

                    if (score.ScoreInfo.Mods.Length == 0 && scoreInfo.Mods.Length > 0)
                    {
                        score.ScoreInfo.Mods = scoreInfo.Mods;
                    }

                    if (score.ScoreInfo.APIMods.Length == 0 && scoreInfo.APIMods.Length > 0)
                    {
                        score.ScoreInfo.APIMods = scoreInfo.APIMods;
                    }

                    var resolvedRulesetStore = rulesetStore ?? game?.Dependencies.Get<RulesetStore>();
                    EnsureScoreResolved(score, resolvedRulesetStore);

                    if (score.Replay == null)
                    {
                        notificationOverlay?.Post(new SimpleErrorNotification
                        {
                            Text = "Selected score does not contain replay data."
                        });
                        return;
                    }

                    var beatmapId = scoreInfo.BeatmapInfo?.ID ?? score.ScoreInfo.BeatmapInfo?.ID;

                    if (beatmapId == null)
                    {
                        notificationOverlay?.Post(new SimpleErrorNotification
                        {
                            Text = "Score is missing beatmap information."
                        });
                        return;
                    }

                    var databasedBeatmap = beatmapManager.QueryBeatmap(b => b.ID == beatmapId.Value);

                    if (databasedBeatmap == null)
                    {
                        notificationOverlay?.Post(new SimpleErrorNotification
                        {
                            Text = "Could not find matching beatmap in the database."
                        });
                        return;
                    }

                    var workingBeatmap = beatmapManager.GetWorkingBeatmap(databasedBeatmap);

                    if (workingBeatmap is DummyWorkingBeatmap)
                    {
                        notificationOverlay?.Post(new SimpleErrorNotification
                        {
                            Text = "Failed to load beatmap file."
                        });
                        return;
                    }

                    scheduleRender(game, host, score, scoreInfo, workingBeatmap, notificationOverlay);
                }
                catch (Exception ex)
                {
                    Logger.Log($"Replayer: Failed to prepare replay render: {ex.Message}", LoggingTarget.Runtime,
                        LogLevel.Error);
                    notificationOverlay?.Post(new SimpleErrorNotification
                    {
                        Text = $"Failed to start replay render: {ex.Message}"
                    });
                }
            });
        }

        private static void scheduleRender(
            OsuGame? game,
            GameHost? host,
            Score databasedScore,
            ScoreInfo requestedScoreInfo,
            WorkingBeatmap workingBeatmap,
            INotificationOverlay? notificationOverlay)
        {
            if (databasedScore.ScoreInfo != null)
            {
                if (databasedScore.ScoreInfo.Mods.Length == 0 && requestedScoreInfo.Mods.Length > 0)
                    databasedScore.ScoreInfo.Mods = requestedScoreInfo.Mods;

                if (databasedScore.ScoreInfo.APIMods.Length == 0 && requestedScoreInfo.APIMods.Length > 0)
                    databasedScore.ScoreInfo.APIMods = requestedScoreInfo.APIMods;
            }

            if (game == null)
            {
                notificationOverlay?.Post(new SimpleErrorNotification
                {
                    Text = "Replay rendering requires an active game instance."
                });
                return;
            }

            var resolvedHost = host
                               ?? game_host_prop?.GetValue(game) as GameHost
                               ?? game.Dependencies.Get<GameHost>();

            if (resolvedHost != null)
            {
                resolvedHost.UpdateThread.Scheduler.Add(() =>
                {
                    try
                    {
                        game.PerformFromScreen(screen =>
                        {
                            screen.Push(new ReplayRenderSettingsScreen(databasedScore, workingBeatmap));
                        }, new[] { typeof(SoloSongSelect) });
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"Replayer: Failed to enter render settings screen: {ex.Message}", LoggingTarget.Runtime,
                            LogLevel.Error);
                        notificationOverlay?.Post(new SimpleErrorNotification
                        {
                            Text = $"Failed to open replay render screen: {ex.Message}"
                        });
                    }
                });
            }
            else
            {
                Logger.Log("Replayer: Could not locate GameHost for update thread scheduling.", LoggingTarget.Runtime,
                    LogLevel.Error);
                notificationOverlay?.Post(new SimpleErrorNotification
                {
                    Text = "Failed to schedule replay render on update thread: GameHost not found."
                });
            }
        }

        public static VideoEncoderOptions? PrepareOptions(
            Score score,
            WorkingBeatmap workingBeatmap,
            IReadOnlyDependencyContainer dependencies,
            INotificationOverlay? notificationOverlay,
            bool extractAudio = true)
        {
            string configuredFfmpeg = ReplayerConfig.Get(ReplayerSetting.FFmpegPath, string.Empty);
            string? ffmpegPath = FFmpegLocator.DetectFFmpegPath(configuredFfmpeg);

            if (string.IsNullOrEmpty(ffmpegPath))
            {
                notificationOverlay?.Post(new SimpleErrorNotification
                {
                    Text = ReplayerStrings.FFmpegNotFound
                });
                return null;
            }

            var rulesetStore = dependencies.Get<RulesetStore>();
            EnsureScoreResolved(score, rulesetStore);

            double playbackRate = CalculatePlaybackRate(score.ScoreInfo);
            bool adjustPitch = ShouldAdjustPitch(score.ScoreInfo);

            Logger.Log(
                $"Replayer: Preparing render with playbackRate={playbackRate:N2}, adjustPitch={adjustPitch}, mods=[{string.Join(", ", score.ScoreInfo.Mods.Select(m => m.Acronym))}]",
                LoggingTarget.Runtime, LogLevel.Debug);

            string defaultOutputDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                "osu! Replays"
            );
            string outputDir = ReplayerConfig.Get(ReplayerSetting.OutputDirectory, defaultOutputDir);

            if (!Directory.Exists(outputDir))
            {
                try
                {
                    Directory.CreateDirectory(outputDir);
                }
                catch
                {
                }
            }

            string safeUser = sanitizeFilename(score.ScoreInfo.User.Username);
            string safeTitle = sanitizeFilename(score.ScoreInfo.BeatmapInfo?.GetDisplayTitle() ?? "Replay");
            string filename = $"{safeUser} - {safeTitle} [{DateTime.Now:yyyyMMdd_HHmmss}].mp4";
            string outputPath = Path.Combine(outputDir, filename);

            int width = 1920;
            int height = 1080;

            try
            {
                var host = dependencies.Get<GameHost>();

                if (host?.Window != null)
                {
                    var clientSize = host.Window.ClientSize;

                    if (clientSize.Width > 0 && clientSize.Height > 0)
                    {
                        width = clientSize.Width;
                        height = clientSize.Height;
                    }
                }
            }
            catch
            {
            }

            width &= ~1;
            height &= ~1;

            bool videoOnly = ReplayerConfig.Get(ReplayerSetting.VideoOnly, false);
            string? audioFilePath = null;

            if (extractAudio && !videoOnly && !HasDynamicRateMod(score.ScoreInfo))
            {
                audioFilePath = ExtractBeatmapAudioTrack(workingBeatmap);
            }

            string bitrateText = ReplayerConfig.Get(ReplayerSetting.VideoBitrate, "10M");
            string maxBitrateText = ReplayerConfig.Get(ReplayerSetting.VideoMaxBitrate, "20M");

            var options = new VideoEncoderOptions
            {
                Width = width,
                Height = height,
                FPS = ReplayerConfig.Get(ReplayerSetting.Framerate, 60),
                EncoderType = ReplayerConfig.Get(ReplayerSetting.VideoEncoder, ReplayerEncoderType.Auto),
                VideoSettingsMode = ReplayerConfig.Get(ReplayerSetting.VideoSettingsMode, ReplayerVideoSettingsMode.Basic),
                RateControlMode = ReplayerConfig.Get(ReplayerSetting.VideoRateControl, ReplayerRateControlMode.CBR),
                CRF = ReplayerConfig.Get(ReplayerSetting.VideoCRF, 18),
                BitrateBps = VideoEncoderOptions.ParseBitrateOrDefault(bitrateText, VideoEncoderOptions.DEFAULT_BITRATE_BPS),
                MaxBitrateBps = VideoEncoderOptions.ParseBitrateOrDefault(maxBitrateText, VideoEncoderOptions.DEFAULT_MAX_BITRATE_BPS),
                Profile = ReplayerConfig.Get(ReplayerSetting.VideoProfile, ReplayerVideoProfile.Auto),
                NvencPreset = ReplayerConfig.Get(ReplayerSetting.VideoNvencPreset, ReplayerNvencPreset.P4),
                QualityVsSpeed = ReplayerConfig.Get(ReplayerSetting.VideoQualityVsSpeed, 50),
                Tuning = ReplayerConfig.Get(ReplayerSetting.VideoTuning, ReplayerVideoTuning.HighQuality),
                GopSeconds = ReplayerConfig.Get(ReplayerSetting.VideoGopSeconds, 2),
                VideoOnly = videoOnly,
                AudioBitrate = ReplayerConfig.Get(ReplayerSetting.AudioBitrate, 320),
                FFmpegPath = ffmpegPath,
                OutputPath = outputPath,
                AudioFilePath = audioFilePath,
                AudioPlaybackRate = playbackRate,
                AdjustPitch = adjustPitch,
                BackgroundDim = ReplayerConfig.Get(ReplayerSetting.BackgroundDim, 0.8),
                RecordResultsScreen = ReplayerConfig.Get(ReplayerSetting.RecordResultsScreen, false),
                ResultsScreenDuration = ReplayerConfig.Get(ReplayerSetting.ResultsScreenDuration, 5),
                SkipIntro = ReplayerConfig.Get(ReplayerSetting.SkipIntro, false),
                CursorMotionBlur = ReplayerConfig.Get(ReplayerSetting.CursorMotionBlur, false),
                CursorMotionBlurDurationMs = ReplayerConfig.Get(ReplayerSetting.CursorMotionBlurDurationMs, 60),
                CursorMotionBlurOpacity = ReplayerConfig.Get(ReplayerSetting.CursorMotionBlurOpacity, 0.2),
                Debug = ReplayerConfig.Get(ReplayerSetting.Debug, false)
            };

            options.Metadata = BuildExportMetadata(score, workingBeatmap, options);
            return options;
        }

        private static readonly JsonSerializerOptions metadata_json_options = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        /// <summary>
        /// Builds standard MP4 metadata tags (title, artist, album, genre, date, creation_time, description)
        /// plus a lossless structured JSON payload in <c>comment</c> containing beatmap, score, and render settings.
        /// </summary>
        public static Dictionary<string, string> BuildExportMetadata(
            Score? score,
            WorkingBeatmap? workingBeatmap,
            VideoEncoderOptions options)
        {
            var metadata = new Dictionary<string, string>();
            var scoreInfo = score?.ScoreInfo;
            var beatmapInfo = scoreInfo?.BeatmapInfo ?? workingBeatmap?.BeatmapInfo;
            var bmMeta = beatmapInfo?.Metadata ?? workingBeatmap?.Metadata;
            var bmDiff = beatmapInfo?.Difficulty;

            string player = scoreInfo?.User?.Username ?? string.Empty;
            string artist = bmMeta?.Artist ?? string.Empty;
            string title = bmMeta?.Title ?? string.Empty;
            string difficulty = beatmapInfo?.DifficultyName ?? string.Empty;
            string creator = bmMeta?.Author?.Username ?? string.Empty;
            string rulesetName = scoreInfo?.Ruleset?.Name ?? beatmapInfo?.Ruleset?.Name ?? string.Empty;
            string[] mods = scoreInfo?.Mods?.Select(m => m.Acronym).Where(a => !string.IsNullOrEmpty(a)).ToArray() ?? Array.Empty<string>();
            bool showHud = ReplayerConfig.Get(ReplayerSetting.ShowHUD, true);
            string replayerVersion = typeof(ReplayRenderPipeline).Assembly.GetName().Version?.ToString() ?? string.Empty;
            var exportedAt = DateTimeOffset.UtcNow;

            string displayBeatmap = beatmapInfo?.GetDisplayTitle()
                                    ?? (!string.IsNullOrEmpty(title) ? $"{artist} - {title}" : "Replay");

            metadata["title"] = !string.IsNullOrEmpty(player) ? $"{player} - {displayBeatmap}" : displayBeatmap;

            if (!string.IsNullOrEmpty(player))
                metadata["artist"] = player;

            if (!string.IsNullOrEmpty(artist) || !string.IsNullOrEmpty(title))
                metadata["album"] = string.IsNullOrEmpty(artist) ? title : $"{artist} - {title}";

            metadata["genre"] = string.IsNullOrEmpty(rulesetName) ? "osu!" : $"osu! ({rulesetName})";
            metadata["date"] = (scoreInfo?.Date ?? exportedAt).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            metadata["creation_time"] = exportedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

            var descParts = new List<string>();
            if (!string.IsNullOrEmpty(displayBeatmap))
                descParts.Add($"Beatmap: {displayBeatmap}");
            if (!string.IsNullOrEmpty(creator))
                descParts.Add($"Mapper: {creator}");

            if (scoreInfo != null)
            {
                string modsText = mods.Length > 0 ? string.Join(string.Empty, mods) : "NM";
                string ppText = scoreInfo.PP.HasValue ? $", {scoreInfo.PP.Value:0.##}pp" : string.Empty;
                descParts.Add($"Score: {player} | {scoreInfo.Rank} | {scoreInfo.TotalScore:N0} | {scoreInfo.Accuracy * 100:0.00}% | {scoreInfo.MaxCombo}x | +{modsText}{ppText}");
            }

            var effectiveRc = options.EffectiveRateControlMode;
            string rateControlDesc = VideoEncoderOptions.UsesTargetBitrate(effectiveRc)
                ? VideoEncoderOptions.UsesMaxBitrate(effectiveRc)
                    ? $"{effectiveRc} {VideoEncoderOptions.FormatBitrate(options.BitrateBps)}/{VideoEncoderOptions.FormatBitrate(Math.Max(options.BitrateBps, options.MaxBitrateBps))}"
                    : $"{effectiveRc} {VideoEncoderOptions.FormatBitrate(options.BitrateBps)}"
                : $"CRF {options.CRF}";

            descParts.Add(
                $"Render: {options.Width}x{options.Height}@{options.FPS}fps | {options.EncoderType} | {rateControlDesc} | Dim {options.BackgroundDim:P0} | Rate {options.AudioPlaybackRate:0.##}x");
            metadata["description"] = string.Join(" | ", descParts);

            var payload = new
            {
                generator = new
                {
                    name = "osu! Replayer",
                    version = replayerVersion
                },
                exportedAt = exportedAt.ToString("O", CultureInfo.InvariantCulture),
                beatmap = beatmapInfo == null && bmMeta == null
                    ? null
                    : new
                    {
                        onlineId = beatmapInfo?.OnlineID ?? -1,
                        beatmapSetId = beatmapInfo?.BeatmapSet?.OnlineID ?? -1,
                        title = bmMeta?.Title,
                        titleUnicode = bmMeta?.TitleUnicode,
                        artist = bmMeta?.Artist,
                        artistUnicode = bmMeta?.ArtistUnicode,
                        creator,
                        difficulty,
                        source = bmMeta?.Source,
                        tags = bmMeta?.Tags,
                        ruleset = beatmapInfo?.Ruleset?.ShortName ?? rulesetName,
                        rulesetId = beatmapInfo?.Ruleset?.OnlineID,
                        starRating = beatmapInfo != null && beatmapInfo.StarRating >= 0 ? Math.Round(beatmapInfo.StarRating, 2) : (double?)null,
                        bpm = beatmapInfo != null ? Math.Round(beatmapInfo.BPM, 2) : (double?)null,
                        lengthMs = beatmapInfo != null ? Math.Round(beatmapInfo.Length, 1) : (double?)null,
                        cs = bmDiff != null ? Math.Round(bmDiff.CircleSize, 2) : (double?)null,
                        ar = bmDiff != null ? Math.Round(bmDiff.ApproachRate, 2) : (double?)null,
                        od = bmDiff != null ? Math.Round(bmDiff.OverallDifficulty, 2) : (double?)null,
                        hp = bmDiff != null ? Math.Round(bmDiff.DrainRate, 2) : (double?)null,
                        md5Hash = beatmapInfo?.MD5Hash,
                        status = beatmapInfo?.Status.ToString()
                    },
                score = scoreInfo == null
                    ? null
                    : new
                    {
                        onlineId = scoreInfo.OnlineID,
                        legacyOnlineId = scoreInfo.LegacyOnlineID,
                        player,
                        playerId = scoreInfo.UserID,
                        date = scoreInfo.Date.ToString("O", CultureInfo.InvariantCulture),
                        rank = scoreInfo.Rank.ToString(),
                        totalScore = scoreInfo.TotalScore,
                        totalScoreWithoutMods = scoreInfo.TotalScoreWithoutMods,
                        legacyTotalScore = scoreInfo.LegacyTotalScore,
                        accuracy = Math.Round(scoreInfo.Accuracy, 6),
                        maxCombo = scoreInfo.MaxCombo,
                        pp = scoreInfo.PP.HasValue ? Math.Round(scoreInfo.PP.Value, 2) : (double?)null,
                        passed = scoreInfo.Passed,
                        mods,
                        statistics = scoreInfo.Statistics?.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value),
                        maximumStatistics = scoreInfo.MaximumStatistics?.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value)
                    },
                render = new
                {
                    width = options.Width,
                    height = options.Height,
                    fps = options.FPS,
                    encoder = options.EncoderType.ToString(),
                    videoSettingsMode = options.VideoSettingsMode.ToString(),
                    rateControl = options.EffectiveRateControlMode.ToString(),
                    crf = options.CRF,
                    bitrateBps = VideoEncoderOptions.UsesTargetBitrate(effectiveRc) ? options.BitrateBps : (int?)null,
                    maxBitrateBps = VideoEncoderOptions.UsesMaxBitrate(effectiveRc) ? Math.Max(options.BitrateBps, options.MaxBitrateBps) : (int?)null,
                    profile = options.EffectiveProfile.ToString(),
                    preset = VideoEncoderOptions.IsNvencEncoder(options.EncoderType)
                        ? options.EffectiveNvencPreset.ToString()
                        : $"QvS={options.EffectiveQualityVsSpeed}",
                    tuning = options.EffectiveTuning.ToString(),
                    gopSeconds = options.EffectiveGopSeconds,
                    videoOnly = options.VideoOnly,
                    audioBitrateKbps = options.AudioBitrate,
                    playbackRate = Math.Round(options.AudioPlaybackRate, 4),
                    adjustPitch = options.AdjustPitch,
                    backgroundDim = Math.Round(options.BackgroundDim, 4),
                    showHud,
                    recordResultsScreen = options.RecordResultsScreen,
                    resultsScreenDuration = options.ResultsScreenDuration,
                    skipIntro = options.SkipIntro,
                    cursorMotionBlur = options.CursorMotionBlur,
                    cursorMotionBlurDurationMs = options.CursorMotionBlur ? options.CursorMotionBlurDurationMs : (int?)null,
                    cursorMotionBlurOpacity = options.CursorMotionBlur ? Math.Round(options.CursorMotionBlurOpacity, 4) : (double?)null,
                    debug = options.Debug
                }
            };

            metadata["comment"] = JsonSerializer.Serialize(payload, metadata_json_options);
            return metadata;
        }

        public static string? ExtractBeatmapAudioTrack(WorkingBeatmap? workingBeatmap)
        {
            if (workingBeatmap == null)
                return null;

            try
            {
                string? audioFilename = workingBeatmap.Metadata?.AudioFile
                                        ?? workingBeatmap.BeatmapInfo?.Metadata?.AudioFile;

                if (string.IsNullOrEmpty(audioFilename))
                {
                    Logger.Log("Replayer: Beatmap metadata does not specify an audio file.", LoggingTarget.Runtime, LogLevel.Debug);
                    return null;
                }

                IHasRealmFiles? realmFiles = (IHasRealmFiles?)workingBeatmap.BeatmapSetInfo
                                             ?? workingBeatmap.BeatmapInfo?.BeatmapSet;

                string? storagePath = realmFiles?.GetPathForFile(audioFilename);

                if (string.IsNullOrEmpty(storagePath) && realmFiles?.Files != null)
                {
                    var match = realmFiles.Files.FirstOrDefault(f =>
                        string.Equals(f.Filename, audioFilename, StringComparison.OrdinalIgnoreCase));
                    storagePath = match?.File?.GetStoragePath();
                }

                Stream? stream = null;

                if (!string.IsNullOrEmpty(storagePath))
                {
                    try
                    {
                        stream = workingBeatmap.GetStream(storagePath);
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"Replayer: Failed to get stream for storage path '{storagePath}': {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
                    }
                }

                if (stream == null)
                {
                    try
                    {
                        stream = workingBeatmap.GetStream(audioFilename);
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"Replayer: Failed to get stream for audio filename '{audioFilename}': {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
                    }
                }

                if (stream == null)
                {
                    Logger.Log($"Replayer: Could not open audio stream for beatmap audio '{audioFilename}'.", LoggingTarget.Runtime, LogLevel.Debug);
                    return null;
                }

                using (stream)
                {
                    string ext = Path.GetExtension(audioFilename);
                    if (string.IsNullOrEmpty(ext))
                        ext = ".mp3";

                    string tempAudioPath = Path.Combine(ReplayRenderSession.GetTempDirectory(), $"osu_replayer_track_{Guid.NewGuid():N}{ext}");

                    using (var fileStream = File.Create(tempAudioPath))
                    {
                        stream.CopyTo(fileStream);
                    }

                    if (!File.Exists(tempAudioPath) || new FileInfo(tempAudioPath).Length == 0)
                    {
                        try
                        {
                            if (File.Exists(tempAudioPath)) File.Delete(tempAudioPath);
                        }
                        catch { }

                        return null;
                    }

                    Logger.Log($"Replayer: Extracted beatmap audio track to '{tempAudioPath}' for fast mode.", LoggingTarget.Runtime, LogLevel.Debug);
                    return tempAudioPath;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Exception while extracting beatmap audio: {ex.Message}", LoggingTarget.Runtime, LogLevel.Error);
                return null;
            }
        }

        public static void CleanupStaleTempFiles(TimeSpan? olderThan = null)
        {
            try
            {
                string tempDir = ReplayRenderSession.GetTempDirectory();
                var maxAge = olderThan ?? TimeSpan.FromMinutes(30);
                var cutoff = DateTime.UtcNow - maxAge;

                string[] patterns = ["osu_replayer_*", "*.raw.mp4"];

                foreach (var pattern in patterns)
                {
                    try
                    {
                        var files = Directory.GetFiles(tempDir, pattern);

                        foreach (var file in files)
                        {
                            try
                            {
                                var fileInfo = new FileInfo(file);

                                if (fileInfo.LastWriteTimeUtc < cutoff)
                                {
                                    File.Delete(file);
                                    Logger.Log($"Replayer: Cleaned up stale temporary file: {file}", LoggingTarget.Runtime, LogLevel.Debug);
                                }
                            }
                            catch
                            {
                                // File might be locked by another process
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed to clean up stale temporary files: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }
        }

        private static string sanitizeFilename(string name)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            string cleaned = new string(Array.FindAll(name.ToCharArray(), c => Array.IndexOf(invalid, c) < 0));
            return string.IsNullOrWhiteSpace(cleaned) ? "Unnamed" : cleaned.Trim();
        }
    }
}
