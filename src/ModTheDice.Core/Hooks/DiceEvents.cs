using System;
using Card;
using Combat;
using Combat.BattleWorld;
using GameData;
using ModTheDice.Logging;
using Relic;
using RollNumber;

namespace ModTheDice.Hooks
{
    public sealed class RNumberChangedEventArgs
    {
        public RNumber Target { get; }
        public int OldValue { get; }
        public int NewValue { get; }

        public RNumberChangedEventArgs(RNumber target, int oldValue, int newValue)
        {
            Target = target;
            OldValue = oldValue;
            NewValue = newValue;
        }
    }

    public sealed class DamageEventArgs
    {
        public Character Target { get; }
        public Damage Damage { get; }

        public DamageEventArgs(Character target, Damage damage)
        {
            Target = target;
            Damage = damage;
        }
    }

    /// <summary>
    /// High-level event bus so mod authors can subscribe to common DICEOMANCER gameplay events
    /// without writing boilerplate Harmony patches for every hook.
    /// </summary>
    public static class DiceEvents
    {
        // Data & Lifecycle
        public static event Action<CardDataManager>? OnCardsLoaded;
        public static event Action<RelicDataManager>? OnRelicsLoaded;
        public static event Action<AbilityDataManager>? OnAbilitiesLoaded;
        public static event Action<DataManager>? OnAllGameDataLoaded;
        public static event Action<MainMenu>? OnMainMenuInitialized;

        // Combat Flow
        public static event Action<BattleManager, EncounterEnemySO>? OnBattleStart;
        public static event Action<BattleManager>? OnBattleWin;
        public static event Action<BattleManager>? OnBattleLeave;
        public static event Action<BattleManager>? OnFirstPlayerTurnMainStart;
        public static event Action<BattleManager, int, bool>? OnWholeNewTurnStart;

        // Cards & Relics
        public static event Action<CardBase>? OnCardCreated;
        public static event Action<CardBase>? OnCardCasted;
        public static event Action<CardBase, bool>? OnCardDiscarded;
        public static event Action<RelicHolder>? OnRelicAdded;

        // Characters & Rollable Numbers (One Dice signature mechanic)
        public static event Action<DamageEventArgs>? OnBeforeTakeDamage;
        public static event Action<RNumberChangedEventArgs>? OnRNumberChanged;

        // Save / Load
        public static event Action<CampaignInformation>? OnBeforeSaveCampaign;
        public static event Action<CampaignInformation>? OnAfterLoadCampaign;

        internal static void RaiseCardsLoaded(CardDataManager m) => SafeInvoke(OnCardsLoaded, m, nameof(OnCardsLoaded));
        internal static void RaiseRelicsLoaded(RelicDataManager m) => SafeInvoke(OnRelicsLoaded, m, nameof(OnRelicsLoaded));
        internal static void RaiseAbilitiesLoaded(AbilityDataManager m) => SafeInvoke(OnAbilitiesLoaded, m, nameof(OnAbilitiesLoaded));
        internal static void RaiseAllGameDataLoaded(DataManager m) => SafeInvoke(OnAllGameDataLoaded, m, nameof(OnAllGameDataLoaded));
        internal static void RaiseMainMenuInitialized(MainMenu menu) => SafeInvoke(OnMainMenuInitialized, menu, nameof(OnMainMenuInitialized));

        internal static void RaiseBattleStart(BattleManager bm, EncounterEnemySO enc) => SafeInvoke(OnBattleStart, bm, enc, nameof(OnBattleStart));
        internal static void RaiseBattleWin(BattleManager bm) => SafeInvoke(OnBattleWin, bm, nameof(OnBattleWin));
        internal static void RaiseBattleLeave(BattleManager bm) => SafeInvoke(OnBattleLeave, bm, nameof(OnBattleLeave));
        internal static void RaiseFirstPlayerTurnMainStart(BattleManager bm) => SafeInvoke(OnFirstPlayerTurnMainStart, bm, nameof(OnFirstPlayerTurnMainStart));
        internal static void RaiseWholeNewTurnStart(BattleManager bm, int turnCount, bool isExtraTurn) => SafeInvoke(OnWholeNewTurnStart, bm, turnCount, isExtraTurn, nameof(OnWholeNewTurnStart));

        internal static void RaiseCardCreated(CardBase card) => SafeInvoke(OnCardCreated, card, nameof(OnCardCreated));
        internal static void RaiseCardCasted(CardBase card) => SafeInvoke(OnCardCasted, card, nameof(OnCardCasted));
        internal static void RaiseCardDiscarded(CardBase card, bool active) => SafeInvoke(OnCardDiscarded, card, active, nameof(OnCardDiscarded));
        internal static void RaiseRelicAdded(RelicHolder relic) => SafeInvoke(OnRelicAdded, relic, nameof(OnRelicAdded));

        internal static void RaiseBeforeTakeDamage(Character target, Damage dmg) => SafeInvoke(OnBeforeTakeDamage, new DamageEventArgs(target, dmg), nameof(OnBeforeTakeDamage));
        internal static void RaiseRNumberChanged(RNumber rn, int oldVal, int newVal) => SafeInvoke(OnRNumberChanged, new RNumberChangedEventArgs(rn, oldVal, newVal), nameof(OnRNumberChanged));

        internal static void RaiseBeforeSaveCampaign(CampaignInformation info) => SafeInvoke(OnBeforeSaveCampaign, info, nameof(OnBeforeSaveCampaign));
        internal static void RaiseAfterLoadCampaign(CampaignInformation info) => SafeInvoke(OnAfterLoadCampaign, info, nameof(OnAfterLoadCampaign));

        private static void SafeInvoke<T>(Action<T>? evt, T arg, string name)
        {
            if (evt == null) return;
            foreach (var d in evt.GetInvocationList())
            {
                try { ((Action<T>)d)(arg); }
                catch (Exception ex) { ModLog.Error(ex, $"Exception in {name} subscriber"); }
            }
        }

        private static void SafeInvoke<T1, T2>(Action<T1, T2>? evt, T1 a1, T2 a2, string name)
        {
            if (evt == null) return;
            foreach (var d in evt.GetInvocationList())
            {
                try { ((Action<T1, T2>)d)(a1, a2); }
                catch (Exception ex) { ModLog.Error(ex, $"Exception in {name} subscriber"); }
            }
        }

        private static void SafeInvoke<T1, T2, T3>(Action<T1, T2, T3>? evt, T1 a1, T2 a2, T3 a3, string name)
        {
            if (evt == null) return;
            foreach (var d in evt.GetInvocationList())
            {
                try { ((Action<T1, T2, T3>)d)(a1, a2, a3); }
                catch (Exception ex) { ModLog.Error(ex, $"Exception in {name} subscriber"); }
            }
        }
    }
}
