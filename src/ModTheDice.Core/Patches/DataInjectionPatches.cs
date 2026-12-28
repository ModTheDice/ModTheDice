using GameData;
using HarmonyLib;
using ModTheDice.Hooks;
using ModTheDice.Registries;

namespace ModTheDice.Patches
{
    /// <summary>
    /// Hooks DICEOMANCER's core ScriptableObject data loaders to inject Mod cards, relics, abilities, sprites, and enemies.
    /// </summary>
    internal static class DataInjectionPatches
    {
        [HarmonyPatch(typeof(CardDataManager), "InitializeData")]
        [HarmonyPostfix]
        private static void CardDataManager_InitializeData_Postfix(CardDataManager __instance)
        {
            ContentRegistry.Instance.InjectAllCards(__instance);
            DiceEvents.RaiseCardsLoaded(__instance);
        }

        [HarmonyPatch(typeof(RelicDataManager), "LoadAllRelic")]
        [HarmonyPostfix]
        private static void RelicDataManager_LoadAllRelic_Postfix(RelicDataManager __instance)
        {
            ContentRegistry.Instance.InjectAllRelics(__instance);
            DiceEvents.RaiseRelicsLoaded(__instance);
        }

        [HarmonyPatch(typeof(AbilityDataManager), "LoadAllAbility")]
        [HarmonyPostfix]
        private static void AbilityDataManager_LoadAllAbility_Postfix(AbilityDataManager __instance)
        {
            ContentRegistry.Instance.InjectAllAbilities(__instance);
            DiceEvents.RaiseAbilitiesLoaded(__instance);
        }

        [HarmonyPatch(typeof(DataManager), nameof(DataManager.LoadAllGameData))]
        [HarmonyPostfix]
        private static void DataManager_LoadAllGameData_Postfix(DataManager __instance)
        {
            ContentRegistry.Instance.InjectAssetsAndEnemies(__instance);
            DiceEvents.RaiseAllGameDataLoaded(__instance);
        }
    }
}
