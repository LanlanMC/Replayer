using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Objects.Drawables;

namespace osu.Game.Rulesets.Replayer.Objects.Drawables
{
    public partial class DrawableReplayerHitObject : DrawableHitObject<HitObject>
    {
        public DrawableReplayerHitObject(HitObject hitObject)
            : base(hitObject)
        {
        }
    }
}
