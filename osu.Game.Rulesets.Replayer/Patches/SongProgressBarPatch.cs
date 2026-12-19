using System;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Game.Rulesets.Replayer.Rendering;
using osu.Game.Screens.Play.HUD;

namespace osu.Game.Rulesets.Replayer.Patches
{
    public static class SongProgressBarPatch
    {
        // Compiled strongly-typed delegates for zero-reflection and zero-boxing per frame
        private static readonly Func<ArgonSongProgressBar, object?>? get_argon_playfield_bar;
        private static readonly Func<ArgonSongProgressBar, object?>? get_argon_audio_bar;
        private static readonly Action<object, float>? set_rounded_bar_length;
        private static readonly Func<SongProgressBar, double>? get_audio_progress;

        private static readonly Func<DefaultSongProgressBar, Box?>? get_default_fill;
        private static readonly Func<DefaultSongProgressBar, Container?>? get_default_handle_base;

        static SongProgressBarPatch()
        {
            try
            {
                // SongProgressBar.AudioProgress getter delegate
                var audioProgressProp = AccessTools.Property(typeof(SongProgressBar), "AudioProgress");

                if (audioProgressProp?.GetGetMethod(true) is { } audioProgressGetter)
                {
                    var param = Expression.Parameter(typeof(SongProgressBar), "bar");
                    var call = Expression.Call(param, audioProgressGetter);
                    get_audio_progress = Expression.Lambda<Func<SongProgressBar, double>>(call, param).Compile();
                }

                // ArgonSongProgressBar: playfieldBar, audioBar
                var playfieldField = AccessTools.Field(typeof(ArgonSongProgressBar), "playfieldBar");

                if (playfieldField != null)
                {
                    var param = Expression.Parameter(typeof(ArgonSongProgressBar), "argon");
                    var fieldAccess = Expression.Field(param, playfieldField);
                    var convert = Expression.Convert(fieldAccess, typeof(object));
                    get_argon_playfield_bar = Expression.Lambda<Func<ArgonSongProgressBar, object?>>(convert, param).Compile();
                }

                var audioBarField = AccessTools.Field(typeof(ArgonSongProgressBar), "audioBar");

                if (audioBarField != null)
                {
                    var param = Expression.Parameter(typeof(ArgonSongProgressBar), "argon");
                    var fieldAccess = Expression.Field(param, audioBarField);
                    var convert = Expression.Convert(fieldAccess, typeof(object));
                    get_argon_audio_bar = Expression.Lambda<Func<ArgonSongProgressBar, object?>>(convert, param).Compile();
                }

                // ArgonSongProgressBar.RoundedBar: Length setter (Action<object, float>)
                var roundedBarType = typeof(ArgonSongProgressBar).GetNestedType("RoundedBar", BindingFlags.NonPublic | BindingFlags.Public);

                if (roundedBarType != null)
                {
                    var lengthProp = AccessTools.Property(roundedBarType, "Length");

                    if (lengthProp?.GetSetMethod(true) is { } setLengthMethod)
                    {
                        var barParam = Expression.Parameter(typeof(object), "bar");
                        var lengthParam = Expression.Parameter(typeof(float), "length");
                        var castBar = Expression.Convert(barParam, roundedBarType);
                        var call = Expression.Call(castBar, setLengthMethod, lengthParam);
                        set_rounded_bar_length = Expression.Lambda<Action<object, float>>(call, barParam, lengthParam).Compile();
                    }
                }

                // DefaultSongProgressBar: fill, handleBase
                var defaultFillField = AccessTools.Field(typeof(DefaultSongProgressBar), "fill");

                if (defaultFillField != null)
                {
                    var param = Expression.Parameter(typeof(DefaultSongProgressBar), "d");
                    var fieldAccess = Expression.Field(param, defaultFillField);
                    get_default_fill = Expression.Lambda<Func<DefaultSongProgressBar, Box?>>(fieldAccess, param).Compile();
                }

                var defaultHandleBaseField = AccessTools.Field(typeof(DefaultSongProgressBar), "handleBase");

                if (defaultHandleBaseField != null)
                {
                    var param = Expression.Parameter(typeof(DefaultSongProgressBar), "d");
                    var fieldAccess = Expression.Field(param, defaultHandleBaseField);
                    get_default_handle_base = Expression.Lambda<Func<DefaultSongProgressBar, Container?>>(fieldAccess, param).Compile();
                }
            }
            catch
            {
                // Any missing symbol degrades gracefully
            }
        }

        public static void ArgonUpdatePostfix(ArgonSongProgressBar __instance)
        {
            if (!FrameStabilityHelper.IsOfflineRendering)
                return;

            try
            {
                if (set_rounded_bar_length != null)
                {
                    if (get_argon_playfield_bar != null && get_argon_playfield_bar(__instance) is { } playfieldBar)
                    {
                        set_rounded_bar_length(playfieldBar, (float)__instance.Progress);
                    }

                    if (get_argon_audio_bar != null && get_audio_progress != null && get_argon_audio_bar(__instance) is { } audioBar)
                    {
                        double audioProgress = get_audio_progress(__instance);
                        set_rounded_bar_length(audioBar, (float)audioProgress);
                    }
                }
            }
            catch
            {
            }
        }

        public static void DefaultUpdatePostfix(DefaultSongProgressBar __instance)
        {
            if (!FrameStabilityHelper.IsOfflineRendering)
                return;

            try
            {
                if (get_audio_progress == null)
                    return;

                double audioProgress = get_audio_progress(__instance);
                float newX = (float)(audioProgress * __instance.DrawWidth);

                if (get_default_fill != null && get_default_fill(__instance) is { } fill)
                    fill.Width = newX;

                if (get_default_handle_base != null && get_default_handle_base(__instance) is { } handleBase)
                    handleBase.X = newX;
            }
            catch
            {
            }
        }
    }
}
