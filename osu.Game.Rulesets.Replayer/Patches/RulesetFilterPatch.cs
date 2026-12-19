using System;
using System.Collections.Generic;
using System.Linq;

// ReSharper disable InconsistentNaming

namespace osu.Game.Rulesets.Replayer.Patches
{
    /// <summary>
    /// Harmony postfix patch targeting <see cref="RealmRulesetStore.AvailableRulesets"/> getter.
    /// Filters out the "Replayer" tooling ruleset stub so it does not appear as a selectable
    /// ruleset in the top toolbar or song select carousel.
    /// </summary>
    public static class RulesetFilterPatch
    {
        public static void AvailableRulesetsPostfix(ref IEnumerable<RulesetInfo>? __result)
        {
            if (__result == null)
                return;

            __result = __result.Where(r => !string.Equals(r?.ShortName, "Replayer", StringComparison.OrdinalIgnoreCase));
        }
    }
}
