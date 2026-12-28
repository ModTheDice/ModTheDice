using Career;
using HarmonyLib;
using ModTheDice.Logging;
using ModTheDice.Modding;
using Utilities;

namespace ModTheDice.Patches
{
    public enum AchievementPolicyMode
    {
        /// <summary>Default ModTheDice behavior: block when gameplay-affecting mods are active, allow for QoL-only setups.</summary>
        Default = 0,
        /// <summary>Always allow Steam achievements regardless of loaded mods.</summary>
        AlwaysAllow = 1,
        /// <summary>Always block Steam achievements regardless of loaded mods.</summary>
        AlwaysBlock = 2
    }

    /// <summary>
    /// Controls Steam achievement unlocking with extensible policy overrides for mods such as AchievementControl.
    /// Hooks both AchievementManager.GainAchievement and DitwUtil.UnlockSteamAchievementByString.
    /// </summary>
    public static class AchievementPatches
    {
        public static AchievementPolicyMode? PolicyOverride { get; set; }

        /// <summary>
        /// When Steam upload is blocked, if true, local in-game achievement progress is still recorded while Steam API calls remain blocked.
        /// </summary>
        public static bool AllowLocalRecordWhenSteamBlocked { get; set; } = false;

        public static AchievementPolicyMode EffectivePolicy => PolicyOverride ?? AchievementPolicyMode.Default;

        public static bool ShouldAllowSteamAchievements()
        {
            return EffectivePolicy switch
            {
                AchievementPolicyMode.AlwaysAllow => true,
                AchievementPolicyMode.AlwaysBlock => false,
                _ => !(ModTheDicePlugin.LoaderConfig.BlockSteamAchievementsWhenModded.Value && ModManager.HasGameplayAffectingMods)
            };
        }

        [HarmonyPatch(typeof(AchievementManager), nameof(AchievementManager.GainAchievement))]
        [HarmonyPrefix]
        private static bool GainAchievement_Prefix(string achievementKey)
        {
            if (!ShouldAllowSteamAchievements() && !AllowLocalRecordWhenSteamBlocked)
            {
                ModLog.Debug($"Blocked achievement '{achievementKey}' (policy={EffectivePolicy}, affectsGameplay={ModManager.HasGameplayAffectingMods}).");
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(DitwUtil), nameof(DitwUtil.UnlockSteamAchievementByString))]
        [HarmonyPrefix]
        private static bool UnlockSteamAchievementByString_Prefix(string apiName)
        {
            if (!ShouldAllowSteamAchievements())
            {
                ModLog.Info($"Blocked Steam achievement upload '{apiName}' (policy={EffectivePolicy}, affectsGameplay={ModManager.HasGameplayAffectingMods}).");
                return false;
            }
            return true;
        }
    }
}
