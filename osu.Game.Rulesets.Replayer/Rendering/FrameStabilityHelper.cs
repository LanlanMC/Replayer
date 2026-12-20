using System;
using System.Collections.Concurrent;
using System.Reflection;
using osu.Framework.Logging;
using osu.Framework.Timing;
using osu.Game.Input.Handlers;
using osu.Game.Replays;
using osu.Game.Rulesets.Replays;
using osu.Game.Rulesets.UI;

namespace osu.Game.Rulesets.Replayer.Rendering
{
    /// <summary>
    /// Helper utilities for offline rendering synchronization and replay seek calibration.
    /// <para>
    /// This is a reflection utility rather than a Harmony patch. It facilitates deterministic
    /// clock state tracking (<see cref="IsOfflineRendering"/>) and deep state reset of
    /// <see cref="FrameStabilityContainer"/> and <see cref="ReplayInputHandler"/> during offline render initialization.
    /// </para>
    /// </summary>
    public static class FrameStabilityHelper
    {
        public static bool IsOfflineRendering { get; set; }

        /// <summary>
        /// Provides dynamic catch-up millisecond threshold for <see cref="FrameStabilityContainer.UpdateSubTree"/>.
        /// In standard gameplay, returns 10.0ms to prevent UI hangs.
        /// During offline rendering, returns 10000.0ms so that the deterministic per-frame sub-stepping
        /// can always finish smoothly without premature cutoff or snowballing delay.
        /// </summary>
        public static double GetMaxCatchupMilliseconds()
        {
            return IsOfflineRendering ? 10000.0 : 10.0;
        }

        private static readonly FieldInfo? manual_clock_field =
            typeof(FrameStabilityContainer).GetField("manualClock", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo? framed_clock_field =
            typeof(FrameStabilityContainer).GetField("framedClock", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo? direction_field =
            typeof(FrameStabilityContainer).GetField("direction", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo? first_consumption_field =
            typeof(FrameStabilityContainer).GetField("firstConsumption", BindingFlags.Instance | BindingFlags.NonPublic);

        public static void ResetFrameStabilityContainer(FrameStabilityContainer? fsc, double targetTime)
        {
            if (fsc == null)
                return;

            ResetReplayHandler(fsc.ReplayInputHandler, targetTime);

            try
            {
                if (framed_clock_field?.GetValue(fsc) is FramedClock framedClock &&
                    manual_clock_field?.GetValue(fsc) is ManualClock manualClock)
                {
                    manualClock.CurrentTime = targetTime;
                    framedClock.ChangeSource(manualClock);
                }

                direction_field?.SetValue(fsc, 1);
                first_consumption_field?.SetValue(fsc, true);
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed to reset FrameStabilityContainer: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }
        }

        private sealed record ReplayHandlerAccessors(FieldInfo? ReplayField, FieldInfo? FrameIndexField, PropertyInfo? CurrentTimeProp);

        private static readonly ConcurrentDictionary<Type, ReplayHandlerAccessors> replay_handler_cache = new();

        public static void ResetReplayHandler(ReplayInputHandler? handler, double targetTime)
        {
            if (handler == null)
                return;

            try
            {
                Type? type = handler.GetType();

                while (type != null && (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(FramedReplayInputHandler<>)))
                    type = type.BaseType;

                if (type == null)
                    return;

                var accessors = replay_handler_cache.GetOrAdd(type, static t => new ReplayHandlerAccessors(
                    t.GetField("replay", BindingFlags.Instance | BindingFlags.NonPublic),
                    t.GetField("currentFrameIndex", BindingFlags.Instance | BindingFlags.NonPublic),
                    t.GetProperty("CurrentTime", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)));

                if (accessors.ReplayField?.GetValue(handler) is Replay replay && accessors.FrameIndexField != null)
                {
                    var frames = replay.Frames;
                    int newIndex = -1;

                    if (frames.Count > 0 && targetTime >= frames[0].Time)
                    {
                        int low = 0;
                        int high = frames.Count - 1;

                        while (low <= high)
                        {
                            int mid = low + ((high - low) >> 1);

                            if (frames[mid].Time <= targetTime)
                            {
                                newIndex = mid;
                                low = mid + 1;
                            }
                            else
                            {
                                high = mid - 1;
                            }
                        }
                    }

                    accessors.FrameIndexField.SetValue(handler, newIndex);
                    accessors.CurrentTimeProp?.SetValue(handler, targetTime);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: Failed to reset replay handler: {ex.Message}", LoggingTarget.Runtime, LogLevel.Debug);
            }
        }
    }
}
