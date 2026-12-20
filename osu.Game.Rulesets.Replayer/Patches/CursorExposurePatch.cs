using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Primitives;
using osu.Framework.Logging;
using osu.Game.Rulesets.Replayer.Rendering;
using osu.Game.Skinning;
using osuTK;

// ReSharper disable InconsistentNaming

namespace osu.Game.Rulesets.Replayer.Patches
{
    /// <summary>
    /// Adds an independent exposure-style cursor motion blur layer for legacy skins during offline rendering.
    /// Zero compile-time dependency on <c>osu.Game.Rulesets.Osu</c>: attaches a separate <c>CursorTrail</c>
    /// instance and overrides its virtual trail parameters via Harmony prefixes for tagged instances only.
    /// </summary>
    public static class CursorExposurePatch
    {
        private const float exposure_fade_exponent = 1.6f;
        private const float exposure_interval_multiplier = 0.12f;

        private static volatile bool enabled;

        public static bool Enabled => enabled;
        public static double DurationMs { get; private set; } = 60.0;
        public static float Opacity { get; private set; } = 0.2f;

        private static bool isActive => FrameStabilityHelper.IsOfflineRendering && enabled;

        public static void Configure(bool enabled, double durationMs, double opacity)
        {
            DurationMs = double.IsFinite(durationMs) ? Math.Clamp(durationMs, 8.0, 250.0) : 60.0;
            Opacity = double.IsFinite(opacity) ? (float)Math.Clamp(opacity, 0.0, 1.0) : 0.2f;
            CursorExposurePatch.enabled = enabled && Opacity > 0f;
        }

        public static void Reset()
        {
            enabled = false;
            DurationMs = 60.0;
            Opacity = 0.2f;
        }

        private sealed class ExposureMarker
        {
        }

        private sealed class OwnerState
        {
            public object? SourceTrailDrawable;
            public object? SourceCursorDrawable;
            public Drawable? Exposure;
            public bool Disabled;
        }

        private static readonly ConditionalWeakTable<object, ExposureMarker> exposure_instances = new();
        private static readonly ConditionalWeakTable<object, OwnerState> owner_states = new();

        private static bool bindingsInitialized;
        private static bool bindingsValid;

        private static Type? cursorTrailType;
        private static Type? legacyCursorTrailType;
        private static Type? legacyCursorType;

        private static FieldInfo? ownerCursorTrailField;
        private static FieldInfo? ownerFadeContainerField;
        private static PropertyInfo? ownerActiveCursorProp;

        private static FieldInfo? cursorSpriteField;
        private static PropertyInfo? cursorScaleProp;
        private static PropertyInfo? cursorExpandedScaleProp;
        private static PropertyInfo? cursorRotationProp;

        private static FieldInfo? legacyTrailSkinField;
        private static FieldInfo? legacyCursorSkinField;

        private static MethodInfo? trailTextureSetter;
        private static MethodInfo? trailOriginSetter;
        private static MethodInfo? trailAllowRotationSetter;
        private static MethodInfo? trailCursorScaleSetter;
        private static MethodInfo? trailNewPartScaleSetter;
        private static MethodInfo? trailPartRotationSetter;

        private static MethodInfo? skinGetConfigBoolMethod;
        private static object? cursorCentreConfigValue;
        private static object? cursorRotateConfigValue;

        internal static bool EnsureBindings(
            Type? osuCursorContainerType,
            Type? resolvedCursorTrailType,
            Func<string, Type?> findType)
        {
            if (bindingsInitialized)
                return bindingsValid;

            bindingsInitialized = true;

            try
            {
                cursorTrailType = resolvedCursorTrailType;
                legacyCursorTrailType = findType("osu.Game.Rulesets.Osu.Skinning.Legacy.LegacyCursorTrail");
                legacyCursorType = findType("osu.Game.Rulesets.Osu.Skinning.Legacy.LegacyCursor");
                var osuCursorType = findType("osu.Game.Rulesets.Osu.UI.Cursor.OsuCursor");
                var osuSkinConfigType = findType("osu.Game.Rulesets.Osu.Skinning.OsuSkinConfiguration");

                if (osuCursorContainerType == null || cursorTrailType == null || osuCursorType == null)
                {
                    Logger.Log("Replayer: CursorExposurePatch missing core osu! cursor types.", LoggingTarget.Runtime, LogLevel.Debug);
                    return false;
                }

                ownerCursorTrailField = AccessTools.Field(osuCursorContainerType, "cursorTrail");
                ownerFadeContainerField = AccessTools.Field(osuCursorContainerType, "fadeContainer");
                ownerActiveCursorProp = osuCursorContainerType.GetProperty("ActiveCursor",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);

                cursorSpriteField = AccessTools.Field(osuCursorType, "cursorSprite");
                cursorScaleProp = AccessTools.Property(osuCursorType, "CursorScale");
                cursorExpandedScaleProp = AccessTools.Property(osuCursorType, "CurrentExpandedScale");
                cursorRotationProp = AccessTools.Property(osuCursorType, "CurrentRotation");

                legacyTrailSkinField = legacyCursorTrailType != null ? AccessTools.Field(legacyCursorTrailType, "skin") : null;
                legacyCursorSkinField = legacyCursorType != null ? AccessTools.Field(legacyCursorType, "skin") : null;

                trailTextureSetter = AccessTools.PropertySetter(cursorTrailType, "Texture");
                trailOriginSetter = AccessTools.PropertySetter(cursorTrailType, "TrailOrigin");
                trailAllowRotationSetter = AccessTools.PropertySetter(cursorTrailType, "AllowPartRotation");
                trailCursorScaleSetter = AccessTools.PropertySetter(cursorTrailType, "CursorScale");
                trailNewPartScaleSetter = AccessTools.PropertySetter(cursorTrailType, "NewPartScale");
                trailPartRotationSetter = AccessTools.PropertySetter(cursorTrailType, "PartRotation");

                if (osuSkinConfigType != null && osuSkinConfigType.IsEnum)
                {
                    var getConfigGeneric = typeof(ISkin).GetMethod(nameof(ISkin.GetConfig));
                    if (getConfigGeneric != null)
                        skinGetConfigBoolMethod = getConfigGeneric.MakeGenericMethod(osuSkinConfigType, typeof(bool));

                    cursorCentreConfigValue = Enum.Parse(osuSkinConfigType, "CursorCentre");
                    cursorRotateConfigValue = Enum.Parse(osuSkinConfigType, "CursorRotate");
                }

                bindingsValid = ownerCursorTrailField != null
                                && ownerFadeContainerField != null
                                && ownerActiveCursorProp != null
                                && cursorScaleProp != null
                                && cursorExpandedScaleProp != null
                                && cursorRotationProp != null
                                && trailTextureSetter != null
                                && trailOriginSetter != null
                                && trailAllowRotationSetter != null
                                && trailCursorScaleSetter != null
                                && trailNewPartScaleSetter != null
                                && trailPartRotationSetter != null
                                && (legacyCursorSkinField != null || legacyTrailSkinField != null);

                if (!bindingsValid)
                {
                    Logger.Log("Replayer: CursorExposurePatch failed to resolve one or more required cursor members.",
                        LoggingTarget.Runtime, LogLevel.Debug);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"Replayer: CursorExposurePatch binding initialization failed: {ex.Message}",
                    LoggingTarget.Runtime, LogLevel.Error);
                bindingsValid = false;
            }

            return bindingsValid;
        }

        public static void CursorContainerUpdatePostfix(object __instance)
        {
            if (!bindingsValid || __instance == null)
                return;

            if (!isActive)
            {
                if (owner_states.TryGetValue(__instance, out var existing) && existing.Exposure != null)
                {
                    removeExposure(existing, ownerFadeContainerField?.GetValue(__instance) as Container<Drawable>);
                    existing.SourceTrailDrawable = null;
                    existing.SourceCursorDrawable = null;
                }

                return;
            }

            if (!owner_states.TryGetValue(__instance, out var state))
            {
                state = new OwnerState();
                owner_states.Add(__instance, state);
            }

            if (state.Disabled)
                return;

            try
            {
                var trailProvider = ownerCursorTrailField!.GetValue(__instance) as SkinnableDrawable;
                var parent = ownerFadeContainerField!.GetValue(__instance) as Container<Drawable>;
                var activeCursor = ownerActiveCursorProp!.GetValue(__instance);

                if (trailProvider == null || parent == null || activeCursor == null)
                    return;

                var cursorSprite = cursorSpriteField?.GetValue(activeCursor) as SkinnableDrawable;
                var currentTrailDrawable = trailProvider.Drawable;
                var currentCursorDrawable = cursorSprite?.Drawable;

                if (!ReferenceEquals(state.SourceTrailDrawable, currentTrailDrawable)
                    || !ReferenceEquals(state.SourceCursorDrawable, currentCursorDrawable))
                {
                    removeExposure(state, parent);

                    state.SourceTrailDrawable = currentTrailDrawable;
                    state.SourceCursorDrawable = currentCursorDrawable;

                    var skin = resolveLegacySkin(currentCursorDrawable, currentTrailDrawable);

                    if (skin != null)
                    {
                        var exposure = createExposureTrail(skin);

                        if (exposure != null)
                        {
                            state.Exposure = exposure;
                            parent.Add(exposure);
                        }
                    }
                }

                if (state.Exposure == null)
                    return;

                // Independent of in-game ShowCursorTrail / provider.Alpha by design.
                state.Exposure.Alpha = Opacity;

                float cursorScale = (cursorScaleProp!.GetValue(activeCursor) as IBindable<float>)?.Value ?? 1f;
                var expandedScale = (Vector2)cursorExpandedScaleProp!.GetValue(activeCursor)!;
                float rotation = (float)cursorRotationProp!.GetValue(activeCursor)!;

                trailCursorScaleSetter!.Invoke(state.Exposure, [new Vector2(cursorScale)]);
                trailNewPartScaleSetter!.Invoke(state.Exposure, [expandedScale]);
                trailPartRotationSetter!.Invoke(state.Exposure, [rotation]);
            }
            catch (Exception ex)
            {
                state.Disabled = true;

                removeExposure(state, state.Exposure?.Parent as Container<Drawable>);
                Logger.Log($"Replayer: Cursor exposure layer disabled for current cursor container: {ex.Message}",
                    LoggingTarget.Runtime, LogLevel.Error);
            }
        }

        private static void removeExposure(OwnerState state, Container<Drawable>? parent)
        {
            if (state.Exposure == null)
                return;

            var exposure = state.Exposure;
            state.Exposure = null;
            exposure_instances.Remove(exposure);

            if (parent != null && ReferenceEquals(exposure.Parent, parent))
                parent.Remove(exposure, true);
            else if (exposure.Parent is Container<Drawable> currentParent)
                currentParent.Remove(exposure, true);
            else
                exposure.Dispose();
        }

        private static ISkin? resolveLegacySkin(object? cursorDrawable, object? trailDrawable)
        {
            // Prefer LegacyCursor.skin since it matches the skin that provides the cursor texture.
            if (cursorDrawable != null
                && legacyCursorType != null
                && legacyCursorSkinField != null
                && legacyCursorType.IsInstanceOfType(cursorDrawable))
            {
                if (legacyCursorSkinField.GetValue(cursorDrawable) is ISkin cursorSkin)
                    return cursorSkin;
            }

            if (trailDrawable != null
                && legacyCursorTrailType != null
                && legacyTrailSkinField != null
                && legacyCursorTrailType.IsInstanceOfType(trailDrawable))
            {
                if (legacyTrailSkinField.GetValue(trailDrawable) is ISkin trailSkin)
                    return trailSkin;
            }

            return null;
        }

        private static Drawable? createExposureTrail(ISkin skin)
        {
            var rawTexture = skin.GetTexture("cursor");
            if (rawTexture == null || cursorTrailType == null)
                return null;

            // Wrap in a TextureRegion so ScaleAdjust changes never mutate a shared Texture held by LegacyCursor.
            var exposureTexture = rawTexture.Crop(new RectangleF(0, 0, 1, 1), Axes.Both);
            exposureTexture.ScaleAdjust = rawTexture.ScaleAdjust * LegacySkin.STABLE_MAGIC_SCALE_FACTOR;

            if (Activator.CreateInstance(cursorTrailType) is not Drawable exposure)
                return null;

            exposure_instances.Add(exposure, new ExposureMarker());

            bool centre = getSkinBool(skin, cursorCentreConfigValue, defaultValue: true);
            bool allowRotation = getSkinBool(skin, cursorRotateConfigValue, defaultValue: false);

            trailTextureSetter!.Invoke(exposure, [exposureTexture]);
            trailOriginSetter!.Invoke(exposure, [centre ? Anchor.Centre : Anchor.TopLeft]);
            trailAllowRotationSetter!.Invoke(exposure, [allowRotation]);

            exposure.Blending = BlendingParameters.Inherit;
            exposure.Alpha = Opacity;

            return exposure;
        }

        private static bool getSkinBool(ISkin skin, object? configKey, bool defaultValue)
        {
            if (skinGetConfigBoolMethod == null || configKey == null)
                return defaultValue;

            try
            {
                if (skinGetConfigBoolMethod.Invoke(skin, [configKey]) is IBindable<bool> bindable)
                    return bindable.Value;
            }
            catch
            {
                // Fall back to legacy skin default if config lookup fails.
            }

            return defaultValue;
        }

        public static bool FadeDurationPrefix(object __instance, ref double __result)
        {
            if (!isActive || !exposure_instances.TryGetValue(__instance, out _))
                return true;

            __result = DurationMs;
            return false;
        }

        public static bool FadeExponentPrefix(object __instance, ref float __result)
        {
            if (!isActive || !exposure_instances.TryGetValue(__instance, out _))
                return true;

            __result = exposure_fade_exponent;
            return false;
        }

        public static bool InterpolateMovementsPrefix(object __instance, ref bool __result)
        {
            if (!isActive || !exposure_instances.TryGetValue(__instance, out _))
                return true;

            __result = true;
            return false;
        }

        public static bool IntervalMultiplierPrefix(object __instance, ref float __result)
        {
            if (!isActive || !exposure_instances.TryGetValue(__instance, out _))
                return true;

            __result = exposure_interval_multiplier;
            return false;
        }

        public static bool AvoidDrawingNearCursorPrefix(object __instance, ref bool __result)
        {
            if (!isActive || !exposure_instances.TryGetValue(__instance, out _))
                return true;

            __result = false;
            return false;
        }
    }
}
