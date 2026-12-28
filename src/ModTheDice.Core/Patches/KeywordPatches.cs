using HarmonyLib;
using Keyword;
using ModTheDice.Models;

namespace ModTheDice.Patches
{
    /// <summary>
    /// Bridges CardKeyWordUtil's hardcoded static keyword query methods to ModTheDice's KeywordRegistry
    /// so custom keywords support numbers, icons, deduplication, and tooltips identically to vanilla keywords.
    /// </summary>
    internal static class KeywordPatches
    {
        [HarmonyPatch(typeof(CardKeyWordUtil), nameof(CardKeyWordUtil.GetHasNumberFromName))]
        [HarmonyPrefix]
        private static bool GetHasNumberFromName_Prefix(string name, ref bool __result)
        {
            if (KeywordRegistry.TryGet(name, out var meta))
            {
                __result = meta.HasNumber;
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(CardKeyWordUtil), nameof(CardKeyWordUtil.GetHasKeywordIconFromName))]
        [HarmonyPrefix]
        private static bool GetHasKeywordIconFromName_Prefix(string name, ref bool __result)
        {
            if (KeywordRegistry.TryGet(name, out var meta))
            {
                __result = !string.IsNullOrEmpty(meta.IconString);
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(CardKeyWordUtil), nameof(CardKeyWordUtil.GetIconStringFromName))]
        [HarmonyPrefix]
        private static bool GetIconStringFromName_Prefix(string keywordName, ref string __result)
        {
            if (KeywordRegistry.TryGet(keywordName, out var meta) && !string.IsNullOrEmpty(meta.IconString))
            {
                __result = meta.IconString!;
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(CardKeyWordUtil), nameof(CardKeyWordUtil.IsUnDuplicatedKeyword))]
        [HarmonyPrefix]
        private static bool IsUnDuplicatedKeyword_Prefix(string name, ref bool __result)
        {
            if (KeywordRegistry.TryGet(name, out var meta))
            {
                __result = meta.IsUnique;
                return false;
            }
            return true;
        }
    }
}
