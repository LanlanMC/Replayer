using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using HarmonyLib;
using osu.Framework.Graphics.Cursor;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Game.Rulesets.UI;
using osu.Game.Screens.Play.HUD;
using osu.Game.Screens.Play.HUD.ClicksPerSecond;
using osu.Game.Screens.Select;

namespace osu.Game.Rulesets.Replayer.Patches
{
    public static class ReplayerRuntime
    {
        private static readonly Lock runtime_lock = new Lock();
        private static volatile bool isInstalled;
        private static volatile bool resourceResolversInitialized;

        public static bool IsInstalled => isInstalled;

        private static readonly ConcurrentDictionary<string, Assembly> satellite_assembly_cache = new(StringComparer.OrdinalIgnoreCase);

        public static Assembly? GetOrLoadSatelliteAssembly(string culture, AssemblyLoadContext? alc = null)
        {
            if (string.IsNullOrEmpty(culture))
                return null;

            if (satellite_assembly_cache.TryGetValue(culture, out var cached))
                return cached;

            var assembly = typeof(ReplayerRuntime).Assembly;
            string assemblyName = assembly.GetName().Name ?? "osu.Game.Rulesets.Replayer";
            string resourcePath = $"{assemblyName}.Resources.Satellite.{culture}.dll";
            using var stream = assembly.GetManifestResourceStream(resourcePath);

            if (stream == null)
                return null;

            var loadContext = alc ?? AssemblyLoadContext.GetLoadContext(assembly);
            Assembly loaded;

            if (loadContext != null && loadContext != AssemblyLoadContext.Default)
            {
                loaded = loadContext.LoadFromStream(stream);
            }
            else
            {
                byte[] bytes = new byte[stream.Length];
                stream.ReadExactly(bytes, 0, bytes.Length);
                loaded = Assembly.Load(bytes);
            }

            return satellite_assembly_cache.GetOrAdd(culture, loaded);
        }

        public static void InitializeResourceResolvers()
        {
            if (resourceResolversInitialized)
                return;

            lock (runtime_lock)
            {
                if (resourceResolversInitialized)
                    return;

                try
                {
                    var assembly = typeof(ReplayerRuntime).Assembly;
                    string assemblyName = assembly.GetName().Name ?? "osu.Game.Rulesets.Replayer";
                    string satellitePrefix = $"{assemblyName}.resources";

                    Assembly? resolveSatellite(string? requestedFullName)
                    {
                        if (string.IsNullOrEmpty(requestedFullName))
                            return null;

                        bool isVortice = requestedFullName.StartsWith("Vortice.MediaFoundation", StringComparison.OrdinalIgnoreCase);
                        bool isSatellite = !isVortice && requestedFullName.StartsWith(satellitePrefix, StringComparison.OrdinalIgnoreCase);

                        if (!isVortice && !isSatellite)
                            return null;

                        var requestedName = new AssemblyName(requestedFullName);

                        if (isVortice && string.Equals(requestedName.Name, "Vortice.MediaFoundation", StringComparison.Ordinal))
                        {
                            string currentDir = Path.GetDirectoryName(assembly.Location) ?? AppDomain.CurrentDomain.BaseDirectory;
                            string candidate = Path.Combine(currentDir, "Vortice.MediaFoundation.dll");
                            if (File.Exists(candidate))
                                return Assembly.LoadFrom(candidate);

                            string candidateBase = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Vortice.MediaFoundation.dll");
                            if (File.Exists(candidateBase))
                                return Assembly.LoadFrom(candidateBase);
                        }

                        if (!string.Equals(requestedName.Name, satellitePrefix, StringComparison.Ordinal))
                            return null;

                        string culture = requestedName.CultureName ?? "";

                        if (string.IsNullOrEmpty(culture))
                            return null;

                        return GetOrLoadSatelliteAssembly(culture);
                    }

                    AppDomain.CurrentDomain.AssemblyResolve += (_, args) => resolveSatellite(args.Name);

                    var alc = AssemblyLoadContext.GetLoadContext(assembly);

                    if (alc != null && alc != AssemblyLoadContext.Default)
                    {
                        alc.Resolving += (context, name) =>
                        {
                            if (name.Name == "Vortice.MediaFoundation")
                            {
                                string currentDir = Path.GetDirectoryName(assembly.Location) ?? AppDomain.CurrentDomain.BaseDirectory;
                                string candidate = Path.Combine(currentDir, "Vortice.MediaFoundation.dll");
                                if (File.Exists(candidate))
                                    return context.LoadFromAssemblyPath(candidate);

                                string candidateBase = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Vortice.MediaFoundation.dll");
                                if (File.Exists(candidateBase))
                                    return context.LoadFromAssemblyPath(candidateBase);
                            }

                            if (name.Name != satellitePrefix)
                                return null;

                            string culture = name.CultureName ?? "";

                            if (string.IsNullOrEmpty(culture))
                                return null;

                            return GetOrLoadSatelliteAssembly(culture, context);
                        };
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log($"Replayer: Failed to initialize embedded satellite resource resolver: {ex.Message}",
                        LoggingTarget.Runtime, LogLevel.Debug);
                }
                finally
                {
                    resourceResolversInitialized = true;
                }
            }
        }

        public static void Install(string harmonyId)
        {
            InitializeResourceResolvers();

            if (isInstalled)
                return;

            lock (runtime_lock)
            {
                if (isInstalled)
                    return;

                try
                {
                    var harmony = new Harmony(harmonyId);
                    int installed = 0;

                    // Patch BeatmapLeaderboardScore (Song Select Leaderboard)
                    installed += patchIsolated(
                        harmony,
                        "BeatmapLeaderboardScore.ContextMenuItems",
                        () =>
                        {
                            var map = typeof(BeatmapLeaderboardScore).GetInterfaceMap(typeof(IHasContextMenu));
                            return map.TargetMethods.FirstOrDefault(m => m.Name.EndsWith("get_ContextMenuItems", StringComparison.Ordinal));
                        },
                        postfix: nameof(ScoreContextMenuPatch.BeatmapLeaderboardScorePostfix),
                        patchClass: typeof(ScoreContextMenuPatch)
                    );

                    // Patch RulesetStore.resolveRulesetDependencyAssembly (Prevent hijacking of satellite resource assemblies)
                    installed += patchIsolated(
                        harmony,
                        "RulesetStore.resolveRulesetDependencyAssembly",
                        () => AccessTools.Method(typeof(RulesetStore), "resolveRulesetDependencyAssembly"),
                        prefix: nameof(RulesetStorePatch.Prefix),
                        patchClass: typeof(RulesetStorePatch)
                    );

                    // Patch RealmRulesetStore.AvailableRulesets (Hide Replayer ruleset stub from client toolbar / song select)
                    installed += patchIsolated(
                        harmony,
                        "RealmRulesetStore.AvailableRulesets",
                        () => AccessTools.PropertyGetter(typeof(RealmRulesetStore), nameof(RealmRulesetStore.AvailableRulesets))
                              ?? AccessTools.Method(typeof(RealmRulesetStore), "get_AvailableRulesets"),
                        postfix: nameof(RulesetFilterPatch.AvailableRulesetsPostfix),
                        patchClass: typeof(RulesetFilterPatch)
                    );

                    // Patch GameHost.Swap (Intercept frame render completion for offline deterministic capture)
                    installed += patchIsolated(
                        harmony,
                        "GameHost.Swap",
                        () => AccessTools.Method(typeof(GameHost), "Swap"),
                        prefix: nameof(GameHostSwapPatch.Prefix),
                        patchClass: typeof(GameHostSwapPatch)
                    );

                    var cursorTrailType = Type.GetType("osu.Game.Rulesets.Osu.UI.Cursor.CursorTrail, osu.Game.Rulesets.Osu")
                                          ?? findTypeInLoadedAssemblies("osu.Game.Rulesets.Osu.UI.Cursor.CursorTrail");

                    // Patch CursorTrail.Update (Bind deterministic offline video clock and reset fade)
                    installed += patchIsolated(
                        harmony,
                        "CursorTrail.Update",
                        () => cursorTrailType != null ? AccessTools.Method(cursorTrailType, "Update") : null,
                        prefix: nameof(CursorTrailPatch.UpdatePrefix),
                        patchClass: typeof(CursorTrailPatch)
                    );

                    var osuCursorContainerType = Type.GetType("osu.Game.Rulesets.Osu.UI.Cursor.OsuCursorContainer, osu.Game.Rulesets.Osu")
                                                 ?? findTypeInLoadedAssemblies("osu.Game.Rulesets.Osu.UI.Cursor.OsuCursorContainer");

                    // Patch OsuCursorContainer + CursorTrail virtual getters for independent offline cursor motion blur
                    if (CursorExposurePatch.EnsureBindings(
                            osuCursorContainerType,
                            cursorTrailType,
                            fullName => Type.GetType($"{fullName}, osu.Game.Rulesets.Osu") ?? findTypeInLoadedAssemblies(fullName)))
                    {
                        installed += patchIsolated(
                            harmony,
                            "OsuCursorContainer.Update",
                            () => osuCursorContainerType?.GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null),
                            postfix: nameof(CursorExposurePatch.CursorContainerUpdatePostfix),
                            patchClass: typeof(CursorExposurePatch)
                        );

                        installed += patchIsolated(
                            harmony,
                            "CursorTrail.get_FadeDuration",
                            () => cursorTrailType != null ? AccessTools.PropertyGetter(cursorTrailType, "FadeDuration") : null,
                            prefix: nameof(CursorExposurePatch.FadeDurationPrefix),
                            patchClass: typeof(CursorExposurePatch)
                        );

                        installed += patchIsolated(
                            harmony,
                            "CursorTrail.get_FadeExponent",
                            () => cursorTrailType != null ? AccessTools.PropertyGetter(cursorTrailType, "FadeExponent") : null,
                            prefix: nameof(CursorExposurePatch.FadeExponentPrefix),
                            patchClass: typeof(CursorExposurePatch)
                        );

                        installed += patchIsolated(
                            harmony,
                            "CursorTrail.get_InterpolateMovements",
                            () => cursorTrailType != null ? AccessTools.PropertyGetter(cursorTrailType, "InterpolateMovements") : null,
                            prefix: nameof(CursorExposurePatch.InterpolateMovementsPrefix),
                            patchClass: typeof(CursorExposurePatch)
                        );

                        installed += patchIsolated(
                            harmony,
                            "CursorTrail.get_IntervalMultiplier",
                            () => cursorTrailType != null ? AccessTools.PropertyGetter(cursorTrailType, "IntervalMultiplier") : null,
                            prefix: nameof(CursorExposurePatch.IntervalMultiplierPrefix),
                            patchClass: typeof(CursorExposurePatch)
                        );

                        installed += patchIsolated(
                            harmony,
                            "CursorTrail.get_AvoidDrawingNearCursor",
                            () => cursorTrailType != null ? AccessTools.PropertyGetter(cursorTrailType, "AvoidDrawingNearCursor") : null,
                            prefix: nameof(CursorExposurePatch.AvoidDrawingNearCursorPrefix),
                            patchClass: typeof(CursorExposurePatch)
                        );
                    }

                    // Patch ArgonSongProgressBar.Update (Immediate deterministic progress during offline rendering)
                    installed += patchIsolated(
                        harmony,
                        "ArgonSongProgressBar.Update",
                        () => AccessTools.Method(typeof(ArgonSongProgressBar), "Update"),
                        prefix: nameof(SongProgressBarPatch.ArgonUpdatePrefix),
                        patchClass: typeof(SongProgressBarPatch)
                    );

                    // Patch DefaultSongProgressBar.Update (Immediate deterministic progress during offline rendering)
                    installed += patchIsolated(
                        harmony,
                        "DefaultSongProgressBar.Update",
                        () => AccessTools.Method(typeof(DefaultSongProgressBar), "Update"),
                        prefix: nameof(SongProgressBarPatch.DefaultUpdatePrefix),
                        patchClass: typeof(SongProgressBarPatch)
                    );

                    // Patch ClicksPerSecondController.Update (O(1) scanning and pruning for offline rendering)
                    installed += patchIsolated(
                        harmony,
                        "ClicksPerSecondController.Update",
                        () => AccessTools.Method(typeof(ClicksPerSecondController), "Update"),
                        prefix: nameof(ClicksPerSecondPatch.UpdatePrefix),
                        patchClass: typeof(ClicksPerSecondPatch)
                    );

                    // Patch FrameStabilityContainer.UpdateSubTree (Uncap 10ms hardware timeout during offline rendering)
                    installed += patchIsolated(
                        harmony,
                        "FrameStabilityContainer.UpdateSubTree",
                        () => AccessTools.Method(typeof(FrameStabilityContainer), nameof(FrameStabilityContainer.UpdateSubTree)),
                        transpiler: nameof(FrameStabilityContainerPatch.UpdateSubTreeTranspiler),
                        patchClass: typeof(FrameStabilityContainerPatch)
                    );

                    // Patch BassAudioMixer.ChannelPlay (Intercept hitsounds for offline collection and suppress physical sound)
                    installed += patchIsolated(
                        harmony,
                        "BassAudioMixer.ChannelPlay",
                        () => AccessTools.Method("osu.Framework.Audio.Mixing.Bass.BassAudioMixer:ChannelPlay"),
                        prefix: nameof(BassAudioMixerPatch.ChannelPlayPrefix),
                        patchClass: typeof(BassAudioMixerPatch)
                    );

                    // Patch BassAudioMixer.ChannelPause (Intercept looping sample stop for offline collection)
                    installed += patchIsolated(
                        harmony,
                        "BassAudioMixer.ChannelPause",
                        () => AccessTools.Method("osu.Framework.Audio.Mixing.Bass.BassAudioMixer:ChannelPause"),
                        prefix: nameof(BassAudioMixerPatch.ChannelPausePrefix),
                        patchClass: typeof(BassAudioMixerPatch)
                    );

                    isInstalled = installed > 0;
                    Logger.Log($"Replayer: Harmony runtime initialization finished with {installed} patches installed.",
                        LoggingTarget.Runtime, LogLevel.Debug);
                }
                catch (Exception ex)
                {
                    Logger.Log($"Replayer: Fatal error during Harmony patch installation: {ex.Message}",
                        LoggingTarget.Runtime, LogLevel.Error);
                }
            }
        }

        private static Type? findTypeInLoadedAssemblies(string fullName)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var type = asm.GetType(fullName);
                if (type != null)
                    return type;
            }

            return null;
        }

        private static int patchIsolated(
            Harmony harmony,
            string name,
            Func<MethodInfo?> targetResolver,
            string? prefix = null,
            string? postfix = null,
            string? transpiler = null,
            Type? patchClass = null)
        {
            try
            {
                var target = targetResolver();

                if (target == null)
                {
                    Logger.Log($"Replayer: Could not resolve target method for {name}", LoggingTarget.Runtime,
                        LogLevel.Debug);
                    return 0;
                }

                var cls = patchClass ?? typeof(ScoreContextMenuPatch);
                var prefixMethod = prefix != null ? AccessTools.Method(cls, prefix) : null;
                var postfixMethod = postfix != null ? AccessTools.Method(cls, postfix) : null;
                var transpilerMethod = transpiler != null ? AccessTools.Method(cls, transpiler) : null;

                harmony.Patch(
                    target,
                    prefixMethod != null ? new HarmonyMethod(prefixMethod) : null,
                    postfixMethod != null ? new HarmonyMethod(postfixMethod) : null,
                    transpilerMethod != null ? new HarmonyMethod(transpilerMethod) : null
                );

                return 1;
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed to install patch for {name}: {ex.Message}", LoggingTarget.Runtime,
                    LogLevel.Error);
                return 0;
            }
        }
    }
}
