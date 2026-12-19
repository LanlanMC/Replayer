using HarmonyLib;
using osu.Game.Rulesets.Replayer.Audio;

namespace osu.Game.Rulesets.Replayer.Patches
{
    public static class BassAudioMixerPatch
    {
        [HarmonyPrefix]
        public static bool ChannelPlayPrefix(object channel, bool restart, ref bool __result)
        {
            if (OfflineHitsoundCollector.IsCollecting)
            {
                OfflineHitsoundCollector.OnChannelPlay(channel, restart);
                __result = true;
                return false;
            }

            return true;
        }

        [HarmonyPrefix]
        public static bool ChannelPausePrefix(object channel, bool flushMixer, ref bool __result)
        {
            if (OfflineHitsoundCollector.IsCollecting)
            {
                OfflineHitsoundCollector.OnChannelPause(channel);
                __result = true;
                return false;
            }

            return true;
        }
    }
}
