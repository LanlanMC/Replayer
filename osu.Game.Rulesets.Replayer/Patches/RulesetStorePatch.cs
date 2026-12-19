using System;
using System.Reflection;

namespace osu.Game.Rulesets.Replayer.Patches
{
    public static class RulesetStorePatch
    {
        public static bool Prefix(ResolveEventArgs args, ref Assembly? __result)
        {
            if (args.Name.Contains(".resources", StringComparison.OrdinalIgnoreCase))
            {
                var an = new AssemblyName(args.Name);

                if (an.Name == "osu.Game.Rulesets.Replayer.resources")
                {
                    string culture = an.CultureName ?? "";

                    if (!string.IsNullOrEmpty(culture))
                    {
                        __result = ReplayerRuntime.GetOrLoadSatelliteAssembly(culture);
                        return false;
                    }
                }

                // Prevent RulesetStore from returning neutral ruleset assembly for any satellite resource request
                __result = null;
                return false;
            }

            return true;
        }
    }
}
