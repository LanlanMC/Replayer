using osu.Game.Beatmaps;
using osu.Game.Rulesets.Objects;

namespace osu.Game.Rulesets.Replayer.Beatmaps
{
    public class ReplayerBeatmapConverter : BeatmapConverter<HitObject>
    {
        public ReplayerBeatmapConverter(IBeatmap beatmap, Ruleset ruleset)
            : base(beatmap, ruleset)
        {
        }

        public override bool CanConvert()
        {
            return false;
        }
    }
}
