using System;
using System.Collections.Generic;
using System.Linq;
using Card;
using Combat;
using Cysharp.Threading.Tasks;
using ModTheDice.Hooks;
using ModTheDice.Logging;
using ModTheDice.Modding;
using ModTheDice.Registries;
using Relic;
using Relic.RelicEffects;
using World;

namespace ModTheDice.Models
{
    /// <summary>
    /// Marks a CustomRelic subclass for automatic discovery and registration (StS2 BaseLib style).
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class DiceRelicAttribute : Attribute
    {
        public string? Id { get; set; }
        public Rarity Rarity { get; set; } = Rarity.Normal;
        public RelicMainType MainType { get; set; } = RelicMainType.NoChargeTrigger;
        public ColorE[] Colors { get; set; } = Array.Empty<ColorE>();
        public int RequiredCharge { get; set; } = 0;
        public bool CanActiveOutsideBattle { get; set; } = false;
        public bool InStandardPool { get; set; } = true;
        public string? Icon { get; set; }
        public bool DisableAutoRegister { get; set; } = false;
    }

    /// <summary>
    /// Single-file CustomRelic base class mirroring Slay the Spire 2 BaseLib's CustomRelicModel.
    /// Handles safe Turn 1 timing (avoiding UpkeepPhase block clearing) and provides clean lifecycle hooks.
    /// </summary>
    public abstract class CustomRelic
    {
        public virtual string RelicId => GetType().Name;
        public LoadedMod? SourceMod { get; internal set; }

        public virtual void OnBattleStart(RelicBase relic) { }
        public virtual void OnFirstTurnStart(RelicBase relic) { }
        public virtual void OnTurnStart(RelicBase relic, int turnCount) { }
        public virtual void OnBattleEnd(RelicBase relic) { }
        public virtual UniTask OnTriggered(RelicBase relic) => UniTask.CompletedTask;

        protected static CharacterPlayer? Player => CharacterPlayer.Instance;
        protected static void GrantBlock(int amount) => CharacterPlayer.Instance?.ApplyBlock(amount);
        protected static void HealPlayer(int amount) => CharacterPlayer.Instance?.TakeHeal(amount);
        protected static void AddGold(int amount) => MoneyManager.Instance?.AddMoney(amount);

        internal RelicBuilder BuildDefinition(DiceRelicAttribute? attr, LoadedMod? mod)
        {
            SourceMod = mod;
            var id = !string.IsNullOrWhiteSpace(attr?.Id) ? attr!.Id! : RelicId;
            var builder = RelicBuilder.Create(id)
                .WithRarity(attr?.Rarity ?? Rarity.Normal)
                .WithMainType(attr?.MainType ?? RelicMainType.NoChargeTrigger)
                .WithColors(attr?.Colors ?? Array.Empty<ColorE>())
                .WithCharge(attr?.RequiredCharge ?? 0, attr?.CanActiveOutsideBattle ?? false)
                .WithSpecialRelicLogic(useSpecialDesKey: true)
                .InStandardPool(attr?.InStandardPool ?? true);

            if (!string.IsNullOrWhiteSpace(attr?.Icon) && mod != null)
            {
                builder.WithIconFile(mod.GetAssetPath(attr!.Icon!));
            }

            return builder;
        }
    }

    internal sealed class CustomRelicProxy : RelicBase
    {
        private static readonly HashSet<CustomRelicProxy> ActiveSubscriptions = new HashSet<CustomRelicProxy>();

        private readonly CustomRelic _model;
        private int _turnCounter;
        private bool _subscribedFirstTurn;

        public CustomRelicProxy(CustomRelic model)
        {
            _model = model;
        }

        private void SubscribeFirstTurn()
        {
            if (_subscribedFirstTurn) return;
            _subscribedFirstTurn = true;
            DiceEvents.OnFirstPlayerTurnMainStart += HandleFirstPlayerTurnMainStart;
            ActiveSubscriptions.Add(this);
        }

        private void UnsubscribeFirstTurn()
        {
            if (!_subscribedFirstTurn) return;
            _subscribedFirstTurn = false;
            DiceEvents.OnFirstPlayerTurnMainStart -= HandleFirstPlayerTurnMainStart;
            ActiveSubscriptions.Remove(this);
        }

        internal static void CleanupAllSubscriptions()
        {
            if (ActiveSubscriptions.Count == 0) return;
            foreach (var proxy in ActiveSubscriptions.ToArray())
            {
                proxy.UnsubscribeFirstTurn();
            }
        }

        public override void BattleStart()
        {
            base.BattleStart();
            _turnCounter = 0;
            SubscribeFirstTurn();
            try { _model.OnBattleStart(this); }
            catch (Exception ex) { ModLog.Error(ex, $"CustomRelic '{_model.RelicId}' OnBattleStart threw", _model.SourceMod?.Id ?? "ModTheDice"); }
        }

        private void HandleFirstPlayerTurnMainStart(Combat.BattleWorld.BattleManager bm)
        {
            // Guard against zombie relic subscriptions if a battle ended abnormally (SL, defeat, quit, or relic removed)
            var rm = RelicManager.Instance;
            if (bm == null || rm == null || !rm.GetAllPlayerRelics().Any(h => h != null && ReferenceEquals(h.Relic, this)))
            {
                UnsubscribeFirstTurn();
                return;
            }

            try { _model.OnFirstTurnStart(this); }
            catch (Exception ex) { ModLog.Error(ex, $"CustomRelic '{_model.RelicId}' OnFirstTurnStart threw", _model.SourceMod?.Id ?? "ModTheDice"); }
        }

        public override void WholeNewTurn()
        {
            base.WholeNewTurn();
            _turnCounter++;
            try
            {
                _model.OnTurnStart(this, _turnCounter);
            }
            catch (Exception ex) { ModLog.Error(ex, $"CustomRelic '{_model.RelicId}' OnTurnStart threw", _model.SourceMod?.Id ?? "ModTheDice"); }
        }

        public override void BattleEnd()
        {
            base.BattleEnd();
            UnsubscribeFirstTurn();
            try { _model.OnBattleEnd(this); }
            catch (Exception ex) { ModLog.Error(ex, $"CustomRelic '{_model.RelicId}' OnBattleEnd threw", _model.SourceMod?.Id ?? "ModTheDice"); }
        }

        public override void Removed()
        {
            UnsubscribeFirstTurn();
            base.Removed();
        }

        public override UniTask SpecialTriggeredEffect()
        {
            try { return _model.OnTriggered(this); }
            catch (Exception ex)
            {
                ModLog.Error(ex, $"CustomRelic '{_model.RelicId}' OnTriggered threw", _model.SourceMod?.Id ?? "ModTheDice");
                return UniTask.CompletedTask;
            }
        }
    }
}
