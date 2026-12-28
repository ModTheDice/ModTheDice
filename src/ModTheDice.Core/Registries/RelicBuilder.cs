using System;
using System.Collections.Generic;
using Card;
using Effects;
using Relic;
using Trigger;
using UnityEngine;

namespace ModTheDice.Registries
{
    /// <summary>
    /// Fluent builder for creating DICEOMANCER RelicSo definitions in C#.
    /// </summary>
    public sealed class RelicBuilder
    {
        public string RelicName { get; }
        public Rarity Rarity { get; private set; } = Rarity.Normal;
        public RelicMainType MainType { get; private set; } = RelicMainType.NoChargeTrigger;
        public List<ColorE> Colors { get; } = new List<ColorE>();
        public bool IsSpecialRelic { get; private set; }
        public bool UseSpecialDesKey { get; private set; }
        public int RequiredChargeCount { get; private set; }
        public bool CanBeActiveNotInBattle { get; private set; }
        public RelicEffectInfo? MainEffect { get; private set; }
        public List<RelicEffectInfo> ExtraEffects { get; } = new List<RelicEffectInfo>();
        public Sprite? Icon { get; private set; }
        public string? IconFilePath { get; private set; }
        public bool AddToStandardPool { get; private set; } = true;

        private RelicBuilder(string relicName)
        {
            RelicName = relicName;
        }

        public static RelicBuilder Create(string relicName) => new RelicBuilder(relicName);

        public RelicBuilder WithRarity(Rarity rarity)
        {
            Rarity = rarity;
            return this;
        }

        public RelicBuilder WithMainType(RelicMainType mainType)
        {
            MainType = mainType;
            return this;
        }

        public RelicBuilder WithColors(params ColorE[] colors)
        {
            Colors.Clear();
            Colors.AddRange(colors);
            return this;
        }

        public RelicBuilder WithSpecialRelicLogic(bool useSpecialDesKey = false)
        {
            IsSpecialRelic = true;
            UseSpecialDesKey = useSpecialDesKey;
            return this;
        }

        public RelicBuilder WithCharge(int requiredChargeCount, bool canActiveOutsideBattle = false)
        {
            RequiredChargeCount = requiredChargeCount;
            CanBeActiveNotInBattle = canActiveOutsideBattle;
            return this;
        }

        public RelicBuilder WithIcon(Sprite sprite)
        {
            Icon = sprite;
            return this;
        }

        public RelicBuilder WithIconFile(string fullPath)
        {
            IconFilePath = fullPath;
            return this;
        }

        public RelicBuilder InStandardPool(bool inPool = true)
        {
            AddToStandardPool = inPool;
            return this;
        }

        public RelicBuilder WithMainTriggerEffect(string triggerType, params EffectInfo[] effects)
        {
            MainEffect = new RelicEffectInfo
            {
                triggerTargetInfo = new TriggerTargetInfo
                {
                    triggerType = triggerType
                },
                effectInfo = effects
            };
            return this;
        }

        public RelicBuilder AddExtraTriggerEffect(string triggerType, params EffectInfo[] effects)
        {
            ExtraEffects.Add(new RelicEffectInfo
            {
                triggerTargetInfo = new TriggerTargetInfo
                {
                    triggerType = triggerType
                },
                effectInfo = effects
            });
            return this;
        }

        public RelicSo BuildRelicSo()
        {
            var so = ScriptableObject.CreateInstance<RelicSo>();
            so.name = RelicName;
            so.hideFlags = HideFlags.DontUnloadUnusedAsset;

            if (Icon != null)
            {
                so.relicIcon = Icon;
            }
            else if (!string.IsNullOrWhiteSpace(IconFilePath))
            {
                so.relicIcon = AssetLoader.LoadSpriteFromFile(IconFilePath!);
            }

            if (so.relicIcon == null)
            {
                so.relicIcon = AssetLoader.CreatePlaceholderSprite(RelicName, new Color(0.76f, 0.56f, 0.22f, 1f));
            }

            so.relicInfo = new RelicInfo
            {
                relicName = RelicName,
                isSpecialRelic = IsSpecialRelic,
                useSpecialDesKey = UseSpecialDesKey,
                relicColors = Colors.ToArray(),
                relicRarity = Rarity,
                relicMainType = MainType,
                requiredChargeCount = RequiredChargeCount,
                canBeActiveNotInBattle = CanBeActiveNotInBattle,
                mainEffectInfo = MainEffect ?? new RelicEffectInfo { effectInfo = Array.Empty<EffectInfo>() },
                extraRelicEffectInfos = ExtraEffects.ToArray()
            };

            return so;
        }
    }
}
