using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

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
        private sealed class CachedResult
        {
            public readonly int SourceCount;
            public readonly IEnumerable<RulesetInfo> Filtered;

            public CachedResult(int sourceCount, IEnumerable<RulesetInfo> filtered)
            {
                SourceCount = sourceCount;
                Filtered = filtered;
            }
        }

        private static readonly ConditionalWeakTable<IEnumerable<RulesetInfo>, CachedResult> cache = new();

        public static void AvailableRulesetsPostfix(ref IEnumerable<RulesetInfo>? __result)
        {
            if (__result == null)
                return;

            int sourceCount = __result switch
            {
                IReadOnlyCollection<RulesetInfo> roc => roc.Count,
                ICollection<RulesetInfo> col => col.Count,
                _ => -1
            };

            if (sourceCount < 0)
            {
                __result = __result.Where(r => !isReplayer(r));
                return;
            }

            if (cache.TryGetValue(__result, out var cached) && cached.SourceCount == sourceCount)
            {
                __result = cached.Filtered;
                return;
            }

            IEnumerable<RulesetInfo> filtered = filterCollection(__result, sourceCount);
            cache.AddOrUpdate(__result, new CachedResult(sourceCount, filtered));
            __result = filtered;
        }

        private static IEnumerable<RulesetInfo> filterCollection(IEnumerable<RulesetInfo> source, int sourceCount)
        {
            if (sourceCount == 0)
                return source;

            int replayerCount = 0;

            if (source is IReadOnlyList<RulesetInfo> list)
            {
                int count = list.Count;

                for (int i = 0; i < count; i++)
                {
                    if (isReplayer(list[i]))
                        replayerCount++;
                }

                if (replayerCount == 0)
                    return source;

                int expectedCount = Math.Max(0, count - replayerCount);
                var filtered = new RulesetInfo[expectedCount];
                int idx = 0;

                for (int i = 0; i < list.Count; i++)
                {
                    var item = list[i];
                    if (isReplayer(item))
                        continue;

                    if (idx < filtered.Length)
                    {
                        filtered[idx++] = item;
                    }
                    else
                    {
                        // Concurrent mutation fallback
                        var expanded = new List<RulesetInfo>(filtered.Length + 4);
                        expanded.AddRange(filtered);
                        expanded.Add(item);

                        for (int j = i + 1; j < list.Count; j++)
                        {
                            if (!isReplayer(list[j]))
                                expanded.Add(list[j]);
                        }

                        return expanded.ToArray();
                    }
                }

                if (idx == filtered.Length)
                    return filtered;

                Array.Resize(ref filtered, idx);
                return filtered;
            }

            foreach (var item in source)
            {
                if (isReplayer(item))
                    replayerCount++;
            }

            if (replayerCount == 0)
                return source;

            var result = new List<RulesetInfo>(Math.Max(0, sourceCount - replayerCount));

            foreach (var item in source)
            {
                if (!isReplayer(item))
                    result.Add(item);
            }

            return result.ToArray();
        }

        private static bool isReplayer(RulesetInfo? ruleset)
            => string.Equals(ruleset?.ShortName, "Replayer", StringComparison.OrdinalIgnoreCase);
    }
}
