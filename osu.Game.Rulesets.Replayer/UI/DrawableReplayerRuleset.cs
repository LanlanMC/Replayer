using System.Collections.Generic;
using osu.Framework.Allocation;
using osu.Framework.Input;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Drawables;
using osu.Game.Rulesets.Replayer.Objects.Drawables;
using osu.Game.Rulesets.UI;

namespace osu.Game.Rulesets.Replayer.UI
{
    [Cached]
    public partial class DrawableReplayerRuleset(
        ReplayerRuleset ruleset,
        IBeatmap beatmap,
        IReadOnlyList<Mod>? mods = null)
        : DrawableRuleset<HitObject>(ruleset, beatmap, mods)
    {
        protected override Playfield CreatePlayfield()
        {
            return new ReplayerPlayfield();
        }

        public override DrawableHitObject<HitObject> CreateDrawableRepresentation(HitObject h)
        {
            return new DrawableReplayerHitObject(h);
        }

        protected override PassThroughInputManager CreateInputManager()
        {
            return new ReplayerInputManager(Ruleset?.RulesetInfo);
        }
    }
}
