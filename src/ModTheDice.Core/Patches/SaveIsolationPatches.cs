using System;
using System.IO;
using System.Reflection;
using Combat;
using HarmonyLib;
using ModTheDice.Hooks;
using ModTheDice.Logging;
using ModTheDice.Modding;
using ModTheDice.Save;
using SaveLoad;
using UnityEngine;

namespace ModTheDice.Patches
{
    /// <summary>
    /// Mirrors Slay the Spire 2's Modded Profile save isolation:
    /// redirects SaveLoadManager._savFolder to /MODDED_FULLVERSAVE/ when any mod sets affects_gameplay=true,
    /// supports custom save-slot folder resolvers (e.g. SaveSlots mod),
    /// and syncs ModSaveStore sidecar JSON alongside CampaignSave.xml.
    /// </summary>
    public static class SaveIsolationPatches
    {
        private static readonly FieldInfo SavFolderField = AccessTools.Field(typeof(SaveLoadManager), "_savFolder");

        public static bool IsSaveIsolated { get; private set; }
        public static string ActiveSaveFolder { get; private set; } = "";
        public static string BaseSaveFolder { get; private set; } = "";

        /// <summary>
        /// Optional hook set by save-slot mods (such as SaveSlots) to map (baseFolder, isModdedIsolated) -> activeSlotFolder.
        /// </summary>
        public static Func<string, bool, string>? SaveFolderResolver { get; set; }

        public static string ComputeTargetSaveFolder(string vanillaDefaultFolder)
        {
            bool isolated = ModTheDicePlugin.LoaderConfig.IsolateModdedSaves.Value && ModManager.HasGameplayAffectingMods;
            IsSaveIsolated = isolated;
            var baseFolder = isolated
                ? Application.persistentDataPath + "/MODDED_FULLVERSAVE/"
                : (string.IsNullOrEmpty(vanillaDefaultFolder) ? Application.persistentDataPath + "/FULLVERSAVE/" : vanillaDefaultFolder);

            BaseSaveFolder = baseFolder;

            if (SaveFolderResolver != null)
            {
                try
                {
                    var resolved = SaveFolderResolver(baseFolder, isolated);
                    if (!string.IsNullOrWhiteSpace(resolved))
                    {
                        return resolved.EndsWith("/") || resolved.EndsWith("\\") ? resolved : resolved + "/";
                    }
                }
                catch (Exception ex)
                {
                    ModLog.Error(ex, "SaveFolderResolver threw an exception; falling back to default folder.");
                }
            }

            return baseFolder;
        }

        public static void ApplySaveFolder(SaveLoadManager? manager, string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder)) return;
            if (!targetFolder.EndsWith("/") && !targetFolder.EndsWith("\\")) targetFolder += "/";

            if (!Directory.Exists(targetFolder))
            {
                Directory.CreateDirectory(targetFolder);
            }

            if (manager != null && SavFolderField != null)
            {
                SavFolderField.SetValue(manager, targetFolder);
            }

            ActiveSaveFolder = targetFolder;
            ModSaveStore.Instance.LoadFromFolder(targetFolder);
        }

        // Note: Verified via Assembly-CSharp IL that SaveLoadManager.Awake only initializes _savFolder / _systemSaveFolder
        // and creates directories without reading any save files, so Postfix redirection executes before any save load.
        [HarmonyPatch(typeof(SaveLoadManager), "Awake")]
        [HarmonyPostfix]
        private static void SaveLoadManager_Awake_Postfix(SaveLoadManager __instance)
        {
            if (__instance == null || SavFolderField == null) return;

            var current = SavFolderField.GetValue(__instance) as string ?? "";
            var target = ComputeTargetSaveFolder(current);

            if (!string.Equals(target, current, StringComparison.OrdinalIgnoreCase))
            {
                ApplySaveFolder(__instance, target);
                ModLog.Info($"Save folder redirected (isolated={IsSaveIsolated}) -> {target}");
            }
            else
            {
                ActiveSaveFolder = current;
            }
        }

        [HarmonyPatch(typeof(SaveLoadManager), nameof(SaveLoadManager.SaveCampaign))]
        [HarmonyPrefix]
        private static void SaveLoadManager_SaveCampaign_Prefix(SaveLoadManager __instance, CampaignInformation campaignInformation)
        {
            if (campaignInformation != null)
            {
                DiceEvents.RaiseBeforeSaveCampaign(campaignInformation);
            }

            var folder = SavFolderField?.GetValue(__instance) as string ?? ActiveSaveFolder;
            ModSaveStore.Instance.SaveToFolder(folder);
        }

        [HarmonyPatch(typeof(SaveLoadManager), nameof(SaveLoadManager.LoadCampaignInfo))]
        [HarmonyPostfix]
        private static void SaveLoadManager_LoadCampaignInfo_Postfix(SaveLoadManager __instance, ref (bool, CampaignInformation) __result)
        {
            var folder = SavFolderField?.GetValue(__instance) as string ?? ActiveSaveFolder;
            if (__result.Item1 && __result.Item2 != null)
            {
                ModSaveStore.Instance.LoadFromFolder(folder);
                DiceEvents.RaiseAfterLoadCampaign(__result.Item2);
            }
            else
            {
                ModSaveStore.Instance.Clear();
            }
        }

        [HarmonyPatch(typeof(CampaignManager), nameof(CampaignManager.NewGameLaunchInitialize))]
        [HarmonyPrefix]
        private static void CampaignManager_NewGameLaunchInitialize_Prefix()
        {
            ModSaveStore.Instance.Clear();
            ModSaveStore.Instance.DeleteFromFolder(ActiveSaveFolder);
        }

        [HarmonyPatch(typeof(SaveLoadManager), nameof(SaveLoadManager.SaveAbandonCampaignStatistics))]
        [HarmonyPostfix]
        private static void SaveLoadManager_SaveAbandonCampaignStatistics_Postfix(SaveLoadManager __instance)
        {
            var folder = SavFolderField?.GetValue(__instance) as string ?? ActiveSaveFolder;
            ModSaveStore.Instance.Clear();
            ModSaveStore.Instance.DeleteFromFolder(folder);
        }

        [HarmonyPatch(typeof(SaveLoadManager), nameof(SaveLoadManager.CheckSaveVersionAndRemoveInvalidSave))]
        [HarmonyPostfix]
        private static void SaveLoadManager_CheckSaveVersionAndRemoveInvalidSave_Postfix(SaveLoadManager __instance)
        {
            var folder = SavFolderField?.GetValue(__instance) as string ?? ActiveSaveFolder;
            if (!string.IsNullOrWhiteSpace(folder) && !File.Exists(Path.Combine(folder, "CampaignSave.xml")))
            {
                ModSaveStore.Instance.Clear();
                ModSaveStore.Instance.DeleteFromFolder(folder);
            }
        }
    }
}
