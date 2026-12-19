using osu.Framework.Input.Bindings;
using osu.Game.Rulesets.UI;

namespace osu.Game.Rulesets.Replayer
{
    public partial class ReplayerInputManager(RulesetInfo? ruleset)
        : RulesetInputManager<ReplayerAction>(ruleset!, 0, SimultaneousBindingMode.Unique);

    public enum ReplayerAction;
}
