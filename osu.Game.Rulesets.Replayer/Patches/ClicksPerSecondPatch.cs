using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using HarmonyLib;
using osu.Framework.Logging;
using osu.Game.Rulesets.Replayer.Rendering;
using osu.Game.Screens.Play;
using osu.Game.Screens.Play.HUD.ClicksPerSecond;

namespace osu.Game.Rulesets.Replayer.Patches
{
    public static class ClicksPerSecondPatch
    {
        private static readonly Func<ClicksPerSecondController, List<double>?>? get_timestamps;
        private static readonly Func<ClicksPerSecondController, IGameplayClock?>? get_clock;
        private static readonly Func<ClicksPerSecondController, IGameplayClock?>? get_gameplay_clock;
        private static readonly Action<ClicksPerSecondController, int>? set_value;

        static ClicksPerSecondPatch()
        {
            try
            {
                var controllerType = typeof(ClicksPerSecondController);

                // timestamps field
                var timestampsField = AccessTools.Field(controllerType, "timestamps");

                if (timestampsField != null)
                {
                    var param = Expression.Parameter(controllerType, "c");
                    var fieldAccess = Expression.Field(param, timestampsField);
                    get_timestamps = Expression.Lambda<Func<ClicksPerSecondController, List<double>?>>(fieldAccess, param).Compile();
                }

                // clock property
                var clockProp = AccessTools.Property(controllerType, "clock");

                if (clockProp?.GetGetMethod(true) is { } clockGetter)
                {
                    var param = Expression.Parameter(controllerType, "c");
                    var call = Expression.Call(param, clockGetter);
                    get_clock = Expression.Lambda<Func<ClicksPerSecondController, IGameplayClock?>>(call, param).Compile();
                }

                // gameplayClock property
                var gameplayClockProp = AccessTools.Property(controllerType, "gameplayClock");

                if (gameplayClockProp?.GetGetMethod(true) is { } gameplayClockGetter)
                {
                    var param = Expression.Parameter(controllerType, "c");
                    var call = Expression.Call(param, gameplayClockGetter);
                    get_gameplay_clock = Expression.Lambda<Func<ClicksPerSecondController, IGameplayClock?>>(call, param).Compile();
                }

                // Value setter
                var valueProp = AccessTools.Property(controllerType, nameof(ClicksPerSecondController.Value));

                if (valueProp?.GetSetMethod(true) is { } valueSetter)
                {
                    var param = Expression.Parameter(controllerType, "c");
                    var valParam = Expression.Parameter(typeof(int), "v");
                    var call = Expression.Call(param, valueSetter, valParam);
                    set_value = Expression.Lambda<Action<ClicksPerSecondController, int>>(call, param, valParam).Compile();
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed to initialize ClicksPerSecondPatch delegates: {ex.Message}",
                    LoggingTarget.Runtime, LogLevel.Debug);
            }
        }

        public static bool UpdatePrefix(ClicksPerSecondController __instance)
        {
            if (!FrameStabilityHelper.IsOfflineRendering)
                return true;

            var timestamps = get_timestamps?.Invoke(__instance);
            var clock = get_clock?.Invoke(__instance);
            var gameplayClock = get_gameplay_clock?.Invoke(__instance);

            if (timestamps == null || clock == null || gameplayClock == null)
                return true;

            double latestValidTime = clock.CurrentTime;
            double earliestTimeValid = latestValidTime - 1000.0 * gameplayClock.GetTrueGameplayRate();

            int count = 0;

            for (int i = timestamps.Count - 1; i >= 0; i--)
            {
                double t = timestamps[i];

                if (t > latestValidTime)
                {
                    timestamps.RemoveAt(i);
                    continue;
                }

                if (t >= earliestTimeValid)
                {
                    count++;
                }
                else
                {
                    // Timestamps are strictly monotonic during forward playback.
                    // Once t < earliestTimeValid, all earlier timestamps (index < i) are guaranteed to be < earliestTimeValid.
                    // Break immediately, turning O(N) full scans into O(K) where K is clicks in the last 1 second.
                    break;
                }
            }

            // Prune ancient timestamps during forward playback if list grows large (e.g. over 128 entries)
            // Keep at least 3 seconds of buffer before earliestTimeValid
            if (timestamps.Count > 128)
            {
                double pruneThreshold = earliestTimeValid - 3000.0;
                int removeCount = 0;

                while (removeCount < timestamps.Count && timestamps[removeCount] < pruneThreshold)
                    removeCount++;

                if (removeCount > 0)
                    timestamps.RemoveRange(0, removeCount);
            }

            set_value?.Invoke(__instance, count);
            return false;
        }
    }
}
