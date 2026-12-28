using System;
using System.Collections.Generic;
using System.Linq;
using Card;
using Combat;
using Cysharp.Threading.Tasks;
using Effects;
using ModTheDice.Logging;
using ModTheDice.Modding;
using ModTheDice.Registries;
using RollNumber;
using UnityEngine;

namespace ModTheDice.Models
{
    /// <summary>
    /// Marks a CustomCard subclass for automatic discovery and registration (StS2 BaseLib style).
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class DiceCardAttribute : Attribute
    {
        public string? Id { get; set; }
        public Rarity Rarity { get; set; } = Rarity.Normal;
        public ColorE[] Colors { get; set; } = new[] { ColorE.Void };
        public ColorE[] Cost { get; set; } = Array.Empty<ColorE>();
        public EffectTargetEnum Target { get; set; } = EffectTargetEnum.TargetOpponent;
        public CardEffectResolveType ResolveType { get; set; } = CardEffectResolveType.Cast;
        public bool InRandomPool { get; set; } = true;
        public string? Art { get; set; }
        public string? Collection { get; set; }
        /// <summary>If true, skips auto-registration even if the class inherits CustomCard.</summary>
        public bool DisableAutoRegister { get; set; } = false;
    }

    /// <summary>
    /// Ergonomic execution context passed into CustomCard.OnCast(CardCastContext).
    /// </summary>
    public sealed class CardCastContext
    {
        public EffectBase Effect { get; }
        public Character? Target { get; }
        public Character? Owner { get; }
        public CharacterPlayer? Player => CharacterPlayer.Instance;
        public IReadOnlyList<Combat.Enemy.CharacterEnemy> Enemies =>
            EnemyManager.Instance != null
                ? EnemyManager.Instance.GetAllEnemy().Where(e => e != null && !e.isDead).ToList()
                : (IReadOnlyList<Combat.Enemy.CharacterEnemy>)Array.Empty<Combat.Enemy.CharacterEnemy>();

        public CardCastContext(EffectBase effect, Character? target)
        {
            Effect = effect;
            Target = target;
            Owner = effect.EffectOwner?.GetOwnerCharacter() ?? CharacterPlayer.Instance;
        }

        public int Number(int index, int fallback = 0)
        {
            if (Effect.rNumbers != null && index >= 0 && index < Effect.rNumbers.Length && Effect.rNumbers[index] != null)
            {
                return Effect.rNumbers[index].GetCollapsedNumber(true);
            }
            return fallback;
        }

        public RNumber? GetRNumber(int index)
        {
            return Effect.rNumbers != null && index >= 0 && index < Effect.rNumbers.Length
                ? Effect.rNumbers[index]
                : null;
        }

        public async UniTask DealDamage(Character? target, int amount, DamageSourceType sourceType = DamageSourceType.DirectDamage, DamageSpecialType specialType = DamageSpecialType.Standard)
        {
            if (target == null || amount <= 0) return;
            var dmg = new Damage(amount, Owner as ICanDealDamage, target, sourceType, specialType);
            await Damage.DealDamage(dmg);
        }

        public async UniTask DealDamageToAllEnemies(int amount, DamageSourceType sourceType = DamageSourceType.DirectDamage)
        {
            foreach (var enemy in Enemies)
            {
                await DealDamage(enemy, amount, sourceType);
            }
        }

        public void GainBlock(int amount, Character? target = null)
        {
            if (amount <= 0) return;
            (target ?? Owner)?.ApplyBlock(amount);
        }

        public void Heal(int amount, Character? target = null)
        {
            if (amount <= 0) return;
            (target ?? Owner)?.TakeHeal(amount);
        }

        public async UniTask DrawCards(int amount)
        {
            if (amount <= 0 || CardManager.Instance == null) return;
            await CardManager.Instance.DrawCards(amount);
        }

        public void AddMana(ColorE color, int amount = 1)
        {
            if (amount <= 0 || ManaManager.Instance == null) return;
            ManaManager.Instance.GenerateManaS(color, amount);
        }
    }

    /// <summary>
    /// Single-file CustomCard base class mirroring Slay the Spire 2 BaseLib's CustomCardModel.
    /// Authors define card metadata, rollable numbers, upgrades, damage preview, and cast logic in one class.
    /// </summary>
    public abstract class CustomCard
    {
        private string? _resolvedId;

        public virtual string CardId => GetType().Name;
        public string EffectiveCardId => !string.IsNullOrWhiteSpace(_resolvedId) ? _resolvedId! : CardId;
        public virtual string EffectDescriptionKey => EffectiveCardId;
        public virtual NumberDef[] Numbers => Array.Empty<NumberDef>();
        public virtual NumberDef[]? UpgradedNumbers => null;
        public virtual ColorE[]? UpgradedCost => null;
        public virtual (string Keyword, int Number)[] Keywords => Array.Empty<(string, int)>();
        public virtual (string Keyword, int Number)[]? UpgradeAddKeywords => null;
        public virtual string[]? UpgradeRemoveKeywords => null;

        /// <summary>
        /// Index in Numbers[] that represents direct attack damage for hover damage preview (-1 to disable).
        /// </summary>
        public virtual int DamagePreviewNumberIndex => -1;

        public LoadedMod? SourceMod { get; internal set; }

        public abstract UniTask OnCast(CardCastContext ctx);

        internal CardBuilder BuildDefinition(DiceCardAttribute? attr, LoadedMod? mod)
        {
            SourceMod = mod;
            var id = !string.IsNullOrWhiteSpace(attr?.Id) ? attr!.Id! : CardId;
            _resolvedId = id;
            var rarity = attr?.Rarity ?? Rarity.Normal;
            var colors = attr?.Colors != null && attr.Colors.Length > 0 ? attr.Colors : new[] { ColorE.Void };
            var cost = attr?.Cost ?? Array.Empty<ColorE>();
            var target = attr?.Target ?? EffectTargetEnum.TargetOpponent;
            var resolve = attr?.ResolveType ?? CardEffectResolveType.Cast;

            var builder = CardBuilder.Create(id)
                .WithRarity(rarity)
                .WithColors(colors)
                .WithManaCost(cost)
                .InRandomPool(attr?.InRandomPool ?? true);

            if (!string.IsNullOrWhiteSpace(attr?.Collection))
                builder.InCollection(attr!.Collection!);

            if (!string.IsNullOrWhiteSpace(attr?.Art) && mod != null)
                builder.WithArtFile(mod.GetAssetPath(attr!.Art!));

            var effId = GetInternalEffectId(id);
            builder.AddSpecialEffectNumbers(effId, target, resolve, Numbers);

            foreach (var kw in Keywords)
            {
                if (!string.IsNullOrWhiteSpace(kw.Keyword))
                    builder.AddKeyword(kw.Keyword, kw.Number);
            }

            // Build CardUpgradeInfo automatically if any upgrade fields are specified
            if (UpgradedNumbers != null || UpgradedCost != null || UpgradeAddKeywords != null || UpgradeRemoveKeywords != null)
            {
                builder.WithUpgrade(BuildUpgradeInfo());
            }

            return builder;
        }

        private CardUpgradeInfo BuildUpgradeInfo()
        {
            var upgrade = new CardUpgradeInfo();

            if (UpgradedNumbers != null && UpgradedNumbers.Length > 0)
            {
                upgrade.changeEffectNumber = true;
                upgrade.effectNumberChangeInfo = new[]
                {
                    new EffectNumberChangeInfo
                    {
                        effectIndex = 0,
                        rNumberInfos = UpgradedNumbers.Select(n => n.ToRNumberInfo()).ToArray()
                    }
                };
            }

            if (UpgradedCost != null)
            {
                upgrade.changeCardCostMana = true;
                upgrade.cardManaCostColorEArrays = UpgradedCost.Select(c => new ColorEArray(c)).ToArray();
            }

            if (UpgradeAddKeywords != null && UpgradeAddKeywords.Length > 0)
            {
                upgrade.addCardKeyword = true;
                upgrade.cardKeyWordInfosToAdd = UpgradeAddKeywords
                    .Select(k => new Keyword.CardKeyWordInfo(k.Keyword, k.Number))
                    .ToArray();
            }

            if (UpgradeRemoveKeywords != null && UpgradeRemoveKeywords.Length > 0)
            {
                upgrade.removeCardKeyword = true;
                upgrade.cardKeyWordInfosToRemove = UpgradeRemoveKeywords;
            }

            return upgrade;
        }

        internal static string GetInternalEffectId(string cardId) => $"MTDCard_{cardId}";
    }

    /// <summary>
    /// Internal EffectBase bridge that routes vanilla EffectUtils instantiation directly into a CustomCard model.
    /// </summary>
    internal sealed class CustomCardEffectProxy : EffectBase
    {
        private readonly CustomCard _model;

        public CustomCardEffectProxy(CustomCard model)
        {
            _model = model;
        }

        public override int GetRNumberCount() => _model.Numbers.Length;

        public override string GetEffectDesKey() => _model.EffectDescriptionKey;

        protected override async UniTask ApplyEffectForTarget(Character targetCharacter)
        {
            try
            {
                var ctx = new CardCastContext(this, targetCharacter);
                await _model.OnCast(ctx);
            }
            catch (Exception ex)
            {
                ModLog.Error(ex, $"CustomCard '{_model.EffectiveCardId}' threw during OnCast", _model.SourceMod?.Id ?? "ModTheDice");
            }
        }

        public override DamagePreviewPackage GetEffectDamagePreview()
        {
            int idx = _model.DamagePreviewNumberIndex;
            if (idx >= 0 && rNumbers != null && idx < rNumbers.Length && rNumbers[idx] != null)
            {
                var range = rNumbers[idx].GetRNumberPossibleRange();
                var preview = new AdjustedDamagePreview
                {
                    HitChance = 1f,
                    MinDamage = range.MinValue,
                    MaxDamage = range.MaxValue
                };
                return new DamagePreviewPackage(preview);
            }
            return base.GetEffectDamagePreview();
        }
    }
}
