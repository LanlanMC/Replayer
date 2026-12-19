using System.Collections.Generic;
using JetBrains.Annotations;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Sprites;
using osu.Game.Beatmaps;
using osu.Game.Configuration;
using osu.Game.Rulesets.Configuration;
using osu.Game.Rulesets.Difficulty;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Replayer.Beatmaps;
using osu.Game.Rulesets.Replayer.Difficulty;
using osu.Game.Rulesets.Replayer.Patches;
using osu.Game.Rulesets.Replayer.UI;
using osu.Game.Rulesets.UI;

namespace osu.Game.Rulesets.Replayer
{
    [UsedImplicitly]
    public class ReplayerRuleset : Ruleset
    {
        static ReplayerRuleset()
        {
            ReplayerRuntime.InitializeResourceResolvers();
        }

        public ReplayerRuleset()
        {
            ReplayerRuntime.Install(ShortName);
        }

        public override string Description => "osu! Replayer";

        public sealed override string ShortName => "Replayer";

        public override string RulesetAPIVersionSupported => "2026.818.0";

        public override IRulesetConfigManager? CreateConfig(SettingsStore? settings) => null;

        public override DrawableRuleset CreateDrawableRulesetWith(IBeatmap beatmap, IReadOnlyList<Mod>? mods = null)
        {
            return new DrawableReplayerRuleset(this, beatmap, mods);
        }

        public override IBeatmapConverter CreateBeatmapConverter(IBeatmap beatmap)
        {
            return new ReplayerBeatmapConverter(beatmap, this);
        }

        public override DifficultyCalculator CreateDifficultyCalculator(IWorkingBeatmap beatmap)
        {
            return new ReplayerDifficultyCalculator(RulesetInfo, beatmap);
        }

        public override IEnumerable<Mod> GetModsFor(ModType type)
        {
            return [];
        }

        public override Drawable CreateIcon() => new SpriteIcon
        {
            Icon = FontAwesome.Solid.Film
        };
    }
}
