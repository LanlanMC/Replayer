using System;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Colour;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Utils;
using osu.Game.Rulesets.Replayer.Rendering;
using osu.Game.Screens.Play.HUD;

namespace osu.Game.Rulesets.Replayer.Patches
{
    public static class SongProgressBarPatch
    {
        // Compiled strongly-typed delegates for zero-reflection and zero-boxing per frame
        private static readonly Func<SongProgressBar, double>? get_audio_progress;
        private static readonly Func<SongProgressBar, double>? get_audio_time;

        private static readonly Func<ArgonSongProgressBar, Container?>? get_argon_playfield_bar;
        private static readonly Func<ArgonSongProgressBar, Container?>? get_argon_audio_bar;
        private static readonly Action<Container, float>? set_rounded_bar_length;
        private static readonly Func<Container, ColourInfo>? get_rounded_bar_accent_colour;
        private static readonly Action<Container, ColourInfo>? set_rounded_bar_accent_colour;
        private static readonly Func<ArgonSongProgressBar, ColourInfo>? get_argon_main_colour;
        private static readonly Func<ArgonSongProgressBar, ColourInfo>? get_argon_catch_up_colour;
        private static readonly Action<CompositeDrawable, Drawable, float>? change_internal_child_depth;

        private static readonly Func<DefaultSongProgressBar, Box?>? get_default_fill;
        private static readonly Func<DefaultSongProgressBar, Container?>? get_default_handle_base;
        private static readonly Func<DefaultSongProgressBar, Container?>? get_default_handle_container;

        static SongProgressBarPatch()
        {
            try
            {
                // SongProgressBar.AudioProgress & AudioTime getter delegates
                var audioProgressProp = AccessTools.Property(typeof(SongProgressBar), "AudioProgress");

                if (audioProgressProp?.GetGetMethod(true) is { } audioProgressGetter)
                {
                    var param = Expression.Parameter(typeof(SongProgressBar), "bar");
                    var call = Expression.Call(param, audioProgressGetter);
                    get_audio_progress = Expression.Lambda<Func<SongProgressBar, double>>(call, param).Compile();
                }

                var audioTimeProp = AccessTools.Property(typeof(SongProgressBar), "AudioTime");

                if (audioTimeProp?.GetGetMethod(true) is { } audioTimeGetter)
                {
                    var param = Expression.Parameter(typeof(SongProgressBar), "bar");
                    var call = Expression.Call(param, audioTimeGetter);
                    get_audio_time = Expression.Lambda<Func<SongProgressBar, double>>(call, param).Compile();
                }

                // ArgonSongProgressBar: playfieldBar, audioBar, mainColour, catchUpColour
                var playfieldField = AccessTools.Field(typeof(ArgonSongProgressBar), "playfieldBar");

                if (playfieldField != null)
                {
                    var param = Expression.Parameter(typeof(ArgonSongProgressBar), "argon");
                    var fieldAccess = Expression.Field(param, playfieldField);
                    var convert = Expression.Convert(fieldAccess, typeof(Container));
                    get_argon_playfield_bar = Expression.Lambda<Func<ArgonSongProgressBar, Container?>>(convert, param).Compile();
                }

                var audioBarField = AccessTools.Field(typeof(ArgonSongProgressBar), "audioBar");

                if (audioBarField != null)
                {
                    var param = Expression.Parameter(typeof(ArgonSongProgressBar), "argon");
                    var fieldAccess = Expression.Field(param, audioBarField);
                    var convert = Expression.Convert(fieldAccess, typeof(Container));
                    get_argon_audio_bar = Expression.Lambda<Func<ArgonSongProgressBar, Container?>>(convert, param).Compile();
                }

                var mainColourField = AccessTools.Field(typeof(ArgonSongProgressBar), "mainColour");

                if (mainColourField != null)
                {
                    var param = Expression.Parameter(typeof(ArgonSongProgressBar), "argon");
                    var fieldAccess = Expression.Field(param, mainColourField);
                    get_argon_main_colour = Expression.Lambda<Func<ArgonSongProgressBar, ColourInfo>>(fieldAccess, param).Compile();
                }

                var catchUpColourField = AccessTools.Field(typeof(ArgonSongProgressBar), "catchUpColour");

                if (catchUpColourField != null)
                {
                    var param = Expression.Parameter(typeof(ArgonSongProgressBar), "argon");
                    var fieldAccess = Expression.Field(param, catchUpColourField);
                    get_argon_catch_up_colour = Expression.Lambda<Func<ArgonSongProgressBar, ColourInfo>>(fieldAccess, param).Compile();
                }

                // CompositeDrawable.ChangeInternalChildDepth(Drawable, float)
                var changeDepthMethod = AccessTools.Method(typeof(CompositeDrawable), "ChangeInternalChildDepth", new[] { typeof(Drawable), typeof(float) });

                if (changeDepthMethod != null)
                {
                    var parentParam = Expression.Parameter(typeof(CompositeDrawable), "parent");
                    var childParam = Expression.Parameter(typeof(Drawable), "child");
                    var depthParam = Expression.Parameter(typeof(float), "depth");
                    var call = Expression.Call(parentParam, changeDepthMethod, childParam, depthParam);
                    change_internal_child_depth = Expression.Lambda<Action<CompositeDrawable, Drawable, float>>(call, parentParam, childParam, depthParam).Compile();
                }

                // ArgonSongProgressBar.RoundedBar: Length setter & AccentColour getter/setter
                var roundedBarType = typeof(ArgonSongProgressBar).GetNestedType("RoundedBar", BindingFlags.NonPublic | BindingFlags.Public);

                if (roundedBarType != null)
                {
                    var lengthProp = AccessTools.Property(roundedBarType, "Length");

                    if (lengthProp?.GetSetMethod(true) is { } setLengthMethod)
                    {
                        var barParam = Expression.Parameter(typeof(Container), "bar");
                        var lengthParam = Expression.Parameter(typeof(float), "length");
                        var castBar = Expression.Convert(barParam, roundedBarType);
                        var call = Expression.Call(castBar, setLengthMethod, lengthParam);
                        set_rounded_bar_length = Expression.Lambda<Action<Container, float>>(call, barParam, lengthParam).Compile();
                    }

                    var accentColourProp = AccessTools.Property(roundedBarType, "AccentColour");

                    if (accentColourProp?.GetGetMethod(true) is { } getAccentColourMethod)
                    {
                        var barParam = Expression.Parameter(typeof(Container), "bar");
                        var castBar = Expression.Convert(barParam, roundedBarType);
                        var call = Expression.Call(castBar, getAccentColourMethod);
                        get_rounded_bar_accent_colour = Expression.Lambda<Func<Container, ColourInfo>>(call, barParam).Compile();
                    }

                    if (accentColourProp?.GetSetMethod(true) is { } setAccentColourMethod)
                    {
                        var barParam = Expression.Parameter(typeof(Container), "bar");
                        var colourParam = Expression.Parameter(typeof(ColourInfo), "colour");
                        var castBar = Expression.Convert(barParam, roundedBarType);
                        var call = Expression.Call(castBar, setAccentColourMethod, colourParam);
                        set_rounded_bar_accent_colour = Expression.Lambda<Action<Container, ColourInfo>>(call, barParam, colourParam).Compile();
                    }
                }

                // DefaultSongProgressBar: fill, handleBase, handleContainer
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

                var defaultHandleContainerField = AccessTools.Field(typeof(DefaultSongProgressBar), "handleContainer");

                if (defaultHandleContainerField != null)
                {
                    var param = Expression.Parameter(typeof(DefaultSongProgressBar), "d");
                    var fieldAccess = Expression.Field(param, defaultHandleContainerField);
                    get_default_handle_container = Expression.Lambda<Func<DefaultSongProgressBar, Container?>>(fieldAccess, param).Compile();
                }
            }
            catch
            {
                // Any missing symbol degrades gracefully
            }
        }

        public static bool ArgonUpdatePrefix(ArgonSongProgressBar __instance)
        {
            if (!FrameStabilityHelper.IsOfflineRendering)
                return true;

            if (set_rounded_bar_length == null ||
                get_audio_progress == null || get_argon_playfield_bar == null || get_argon_audio_bar == null)
            {
                return true;
            }

            try
            {
                var playfieldBar = get_argon_playfield_bar(__instance);

                if (playfieldBar != null)
                    set_rounded_bar_length(playfieldBar, (float)__instance.Progress);

                var audioBar = get_argon_audio_bar(__instance);

                if (audioBar != null)
                {
                    set_rounded_bar_length(audioBar, (float)get_audio_progress(__instance));

                    if (get_audio_time != null)
                    {
                        double audioTime = get_audio_time(__instance);
                        double trackTime = (__instance.EndTime - __instance.StartTime) * __instance.Progress;

                        if (change_internal_child_depth != null)
                        {
                            float targetDepth = trackTime > audioTime ? -1f : 1f;
                            if (audioBar.Depth != targetDepth)
                                change_internal_child_depth(__instance, audioBar, targetDepth);
                        }

                        if (get_argon_main_colour != null && get_argon_catch_up_colour != null &&
                            get_rounded_bar_accent_colour != null && set_rounded_bar_accent_colour != null)
                        {
                            float timeDelta = (float)Math.Abs(audioTime - trackTime);
                            const float colour_transition_threshold = 20000f;

                            var targetColour = Interpolation.ValueAt(
                                Math.Min(timeDelta, colour_transition_threshold),
                                get_argon_main_colour(__instance),
                                get_argon_catch_up_colour(__instance),
                                0, colour_transition_threshold,
                                Easing.OutQuint);

                            if (!get_rounded_bar_accent_colour(audioBar).Equals(targetColour))
                                set_rounded_bar_accent_colour(audioBar, targetColour);
                        }
                    }
                }

                return false;
            }
            catch
            {
                return true;
            }
        }

        public static bool DefaultUpdatePrefix(DefaultSongProgressBar __instance)
        {
            if (!FrameStabilityHelper.IsOfflineRendering)
                return true;

            if (get_audio_progress == null || get_default_fill == null || get_default_handle_base == null)
                return true;

            try
            {
                var fill = get_default_fill(__instance);
                var handleBase = get_default_handle_base(__instance);

                if (fill == null || handleBase == null)
                    return true;

                var handleContainer = get_default_handle_container?.Invoke(__instance);

                if (handleContainer != null)
                {
                    float targetHeight = __instance.Height - handleContainer.Height;
                    if (MathF.Abs(handleBase.Height - targetHeight) > 1e-4f)
                        handleBase.Height = targetHeight;
                }

                double audioProgress = get_audio_progress(__instance);
                float newX = (float)(audioProgress * __instance.DrawWidth);

                if (MathF.Abs(fill.Width - newX) > 1e-4f)
                    fill.Width = newX;

                if (MathF.Abs(handleBase.X - newX) > 1e-4f)
                    handleBase.X = newX;

                return false;
            }
            catch
            {
                return true;
            }
        }
    }
}
