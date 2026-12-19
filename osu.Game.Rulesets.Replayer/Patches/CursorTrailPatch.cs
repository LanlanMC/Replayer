using System.Reflection;
using HarmonyLib;
using osu.Framework.Graphics;
using osu.Framework.Timing;
using osu.Game.Rulesets.Replayer.Rendering;

// ReSharper disable InconsistentNaming

namespace osu.Game.Rulesets.Replayer.Patches
{
    public static class CursorTrailPatch
    {
        /// <summary>
        /// An independent deterministic offline video clock for CursorTrail.
        /// Advances strictly in video time (1000.0 / FPS per frame), decoupled from beatmap rate or tempo changes.
        /// </summary>
        public static IFrameBasedClock? VideoClock { get; set; }

        private static FieldInfo? timeOffsetField;
        private static FieldInfo? timeField;

        public static void UpdatePrefix(Drawable __instance)
        {
            if (FrameStabilityHelper.IsOfflineRendering && VideoClock != null)
            {
                if (!ReferenceEquals(__instance.Clock, VideoClock))
                {
                    __instance.Clock = VideoClock;
                    __instance.ProcessCustomClock = false;

                    timeOffsetField ??= AccessTools.Field(__instance.GetType(), "timeOffset");
                    timeField ??= AccessTools.Field(__instance.GetType(), "time");

                    timeOffsetField?.SetValue(__instance, VideoClock.CurrentTime);
                    timeField?.SetValue(__instance, 0f);
                }
            }
        }
    }
}
