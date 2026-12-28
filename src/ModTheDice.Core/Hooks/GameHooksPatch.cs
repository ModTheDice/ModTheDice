using Card;
using Combat;
using Combat.BattleWorld;
using HarmonyLib;
using Relic;
using RollNumber;

namespace ModTheDice.Hooks
{
    /// <summary>
    /// Internal Harmony patches that feed ModTheDice.Hooks.DiceEvents.
    /// </summary>
    internal static class GameHooksPatch
    {
        [HarmonyPatch(typeof(MainMenu), "Initialize")]
        [HarmonyPostfix]
        private static void MainMenu_Initialize_Postfix(MainMenu __instance)
        {
            DiceEvents.RaiseMainMenuInitialized(__instance);
        }

        [HarmonyPatch(typeof(BattleManager), nameof(BattleManager.BattleInitialize))]
        [HarmonyPostfix]
        private static void BattleManager_BattleInitialize_Postfix(BattleManager __instance, EncounterEnemySO encounterEnemySo)
        {
            DiceEvents.RaiseBattleStart(__instance, encounterEnemySo);
        }

        [HarmonyPatch(typeof(BattleManager), nameof(BattleManager.Win))]
        [HarmonyPostfix]
        private static void BattleManager_Win_Postfix(BattleManager __instance)
        {
            DiceEvents.RaiseBattleWin(__instance);
        }

        [HarmonyPatch(typeof(BattleManager), nameof(BattleManager.LeaveBattle))]
        [HarmonyPostfix]
        private static void BattleManager_LeaveBattle_Postfix(BattleManager __instance)
        {
            DiceEvents.RaiseBattleLeave(__instance);
        }

        [HarmonyPatch(typeof(BattleManager), "BattleFirstPlayerTurnMainStart")]
        [HarmonyPostfix]
        private static void BattleManager_BattleFirstPlayerTurnMainStart_Postfix(BattleManager __instance)
        {
            DiceEvents.RaiseFirstPlayerTurnMainStart(__instance);
        }

        [HarmonyPatch(typeof(BattleManager), "StartWholeNewTurn")]
        [HarmonyPostfix]
        private static void BattleManager_StartWholeNewTurn_Postfix(BattleManager __instance, bool isExtraTurn)
        {
            DiceEvents.RaiseWholeNewTurnStart(__instance, __instance.GetTurnCount(), isExtraTurn);
        }

        [HarmonyPatch(typeof(CardManager), nameof(CardManager.GenerateCardObjFromCardInfo), new[] { typeof(CardInfo), typeof(OwnerShip) })]
        [HarmonyPostfix]
        private static void CardManager_GenerateCard_Postfix(CardBase __result)
        {
            if (__result != null) DiceEvents.RaiseCardCreated(__result);
        }

        [HarmonyPatch(typeof(CardManager), "TryToUseCard")]
        [HarmonyPostfix]
        private static void CardManager_TryToUseCard_Postfix(CardBase card, bool __result)
        {
            if (__result && card != null) DiceEvents.RaiseCardCasted(card);
        }

        [HarmonyPatch(typeof(CardManager), nameof(CardManager.CardDiscardLogic))]
        [HarmonyPostfix]
        private static void CardManager_CardDiscardLogic_Postfix(CardBase card, bool isActivelyDiscard)
        {
            if (card != null) DiceEvents.RaiseCardDiscarded(card, isActivelyDiscard);
        }

        [HarmonyPatch(typeof(RelicManager), nameof(RelicManager.TryAddRelicToPlayer))]
        [HarmonyPostfix]
        private static void RelicManager_TryAddRelic_Postfix(RelicHolder relic, bool __result)
        {
            if (__result && relic != null) DiceEvents.RaiseRelicAdded(relic);
        }

        [HarmonyPatch(typeof(Character), nameof(Character.TakeDamage))]
        [HarmonyPrefix]
        private static void Character_TakeDamage_Prefix(Character __instance, Damage damage)
        {
            if (__instance != null && damage != null)
            {
                DiceEvents.RaiseBeforeTakeDamage(__instance, damage);
            }
        }

        [HarmonyPatch(typeof(RNumber), nameof(RNumber.SetNumberRegular))]
        [HarmonyPrefix]
        private static void RNumber_SetNumberRegular_Prefix(RNumber __instance, out int __state)
        {
            __state = __instance != null ? __instance.GetStableIntNumber() : 0;
        }

        [HarmonyPatch(typeof(RNumber), nameof(RNumber.SetNumberRegular))]
        [HarmonyPostfix]
        private static void RNumber_SetNumberRegular_Postfix(RNumber __instance, int value, int __state)
        {
            if (__instance != null && value != __state)
            {
                DiceEvents.RaiseRNumberChanged(__instance, __state, value);
            }
        }
    }
}
