using System.Collections.Generic;
using HarmonyLib;
using ModTheDice.Localization;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.Localization.Tables;

namespace ModTheDice.Patches
{
    /// <summary>
    /// Ensures mod localization entries are injected whenever Unity Localization formats a string
    /// or resolves an untranslated key, supporting full SmartFormat variables and locale switches.
    /// </summary>
    internal static class LocalizationPatches
    {
        [HarmonyPatch(typeof(LocalizedStringDatabase), "GenerateLocalizedString")]
        [HarmonyPrefix]
        private static void GenerateLocalizedString_Prefix(
            StringTable table,
            ref StringTableEntry entry,
            TableReference tableReference,
            TableEntryReference tableEntryReference,
            Locale locale)
        {
            if (table != null)
            {
                LocalizationManager.EnsureTableInjected(table, locale);
                if (entry == null && !string.IsNullOrEmpty(tableEntryReference.Key))
                {
                    entry = table.GetEntry(tableEntryReference.Key);
                }
            }
        }

        [HarmonyPatch(typeof(LocalizedStringDatabase), "ProcessUntranslatedText")]
        [HarmonyPrefix]
        private static bool ProcessUntranslatedText_Prefix(
            string key,
            TableReference tableReference,
            StringTable table,
            Locale locale,
            ref string __result)
        {
            var tableName = table != null ? table.TableCollectionName : tableReference.TableCollectionName;
            if (!string.IsNullOrEmpty(tableName) &&
                !string.IsNullOrEmpty(key) &&
                LocalizationManager.TryResolveFallbackText(tableName, key, locale, out var value))
            {
                if (table != null)
                {
                    var added = table.AddEntry(key, value);
                    if (value != null && value.IndexOf('{') >= 0 && value.IndexOf('}') >= 0)
                    {
                        added.IsSmart = true;
                    }
                }
                __result = value;
                return false;
            }
            return true;
        }
    }
}
