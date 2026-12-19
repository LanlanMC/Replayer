using System.Collections.Generic;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.UserInterface;
using osu.Game.Graphics.UserInterface;
using osu.Game.Rulesets.Replayer.Localisation;
using osu.Game.Rulesets.Replayer.Rendering;
using osu.Game.Scoring;
using osu.Game.Screens.Play.Leaderboards;
using osu.Game.Screens.Select;

// ReSharper disable InconsistentNaming

namespace osu.Game.Rulesets.Replayer.Patches
{
    public static class ScoreContextMenuPatch
    {
        public static MenuItem[]? BeatmapLeaderboardScorePostfix(MenuItem[]? __result,
                                                                 BeatmapLeaderboardScore? __instance)
        {
            if (__result == null || __instance == null)
                return __result;

            // Only add the render video option when viewing the Local Leaderboard
            var wedge = __instance.FindClosestParent<BeatmapLeaderboardWedge>();
            if (wedge == null || wedge.Scope.Value != BeatmapLeaderboardScope.Local)
                return __result;

            // Must have local replay files to render
            if (__instance.Score?.Files.Count <= 0)
                return __result;

            return InjectRenderMenuItem(__result, __instance, __instance.Score);
        }

        private static MenuItem[] InjectRenderMenuItem(MenuItem[] items, CompositeDrawable contextDrawable,
                                                       ScoreInfo? score)
        {
            if (score == null)
                return items;

            var list = new List<MenuItem>(items);

            if (list.Count > 0)
            {
                list.Insert(list.Count - 1, new OsuMenuItem(ReplayerStrings.RenderVideo, MenuItemType.Standard, () =>
                {
                    ReplayRenderPipeline.RequestRender(score, contextDrawable);
                }));
            }
            else
            {
                list.Add(new OsuMenuItem(ReplayerStrings.RenderVideo, MenuItemType.Standard, () =>
                {
                    ReplayRenderPipeline.RequestRender(score, contextDrawable);
                }));
            }

            return list.ToArray();
        }
    }
}
