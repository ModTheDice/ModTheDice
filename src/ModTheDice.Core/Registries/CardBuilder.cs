using System;
using System.Collections.Generic;
using Card;
using Effects;
using HarmonyLib;
using Keyword;
using UnityEngine;

namespace ModTheDice.Registries
{
    /// <summary>
    /// Fluent builder for creating DICEOMANCER CardSo definitions in C# without Unity Editor assets.
    /// </summary>
    public sealed class CardBuilder
    {
        private static readonly System.Reflection.FieldInfo CardInfoField =
            AccessTools.Field(typeof(CardSo), "cardInfo");

        public string CardName { get; }
        public Rarity Rarity { get; private set; } = Rarity.Normal;
        public List<ColorE> Colors { get; } = new List<ColorE>();
        public List<ColorEArray> ManaCosts { get; } = new List<ColorEArray>();
        public List<CardEffectInfo> Effects { get; } = new List<CardEffectInfo>();
        public List<CardKeyWordInfo> Keywords { get; } = new List<CardKeyWordInfo>();
        public CardUpgradeInfo UpgradeInfo { get; private set; }
        public Sprite? CardArt { get; private set; }
        public string? ArtFilePath { get; private set; }
        public bool AddToRandomPool { get; private set; } = true;
        public string? TargetCollectionName { get; private set; }

        private CardBuilder(string cardName)
        {
            CardName = cardName;
        }

        public static CardBuilder Create(string cardName) => new CardBuilder(cardName);

        public CardBuilder WithRarity(Rarity rarity)
        {
            Rarity = rarity;
            return this;
        }

        public CardBuilder WithColors(params ColorE[] colors)
        {
            Colors.Clear();
            Colors.AddRange(colors);
            return this;
        }

        public CardBuilder WithManaCost(params ColorE[] singleColorCosts)
        {
            ManaCosts.Clear();
            foreach (var c in singleColorCosts)
            {
                ManaCosts.Add(new ColorEArray(c));
            }
            return this;
        }

        public CardBuilder WithFlexibleManaCost(params ColorEArray[] costSlots)
        {
            ManaCosts.Clear();
            ManaCosts.AddRange(costSlots);
            return this;
        }

        public CardBuilder WithArt(Sprite sprite)
        {
            CardArt = sprite;
            return this;
        }

        public CardBuilder WithArtFile(string fullPath)
        {
            ArtFilePath = fullPath;
            return this;
        }

        public CardBuilder InRandomPool(bool inPool = true)
        {
            AddToRandomPool = inPool;
            return this;
        }

        public CardBuilder InCollection(string collectionName)
        {
            TargetCollectionName = collectionName;
            return this;
        }

        public CardBuilder AddEffect(
            string effectName,
            EffectTargetEnum target = EffectTargetEnum.TargetOpponent,
            CardEffectResolveType resolveType = CardEffectResolveType.Cast,
            params int[] numbers)
        {
            var info = new EffectInfo
            {
                effectName = effectName,
                effectTargetEnum = target,
                cardEffectResolveType = resolveType,
                isPositive = true,
                effectNumberInfos = BuildNumberInfos(numbers)
            };

            Effects.Add(new CardEffectInfo
            {
                cardEffectResolveType = resolveType,
                effectInfo = info
            });
            return this;
        }

        public CardBuilder AddSpecialEffect(
            string specialEffectId,
            EffectTargetEnum target = EffectTargetEnum.TargetOpponent,
            CardEffectResolveType resolveType = CardEffectResolveType.Cast,
            Action<EffectInfo>? configure = null,
            params int[] numbers)
        {
            var info = new EffectInfo
            {
                effectName = "SpecialEffect",
                specialEffectString = specialEffectId,
                effectTargetEnum = target,
                cardEffectResolveType = resolveType,
                isPositive = true,
                effectNumberInfos = BuildNumberInfos(numbers)
            };
            configure?.Invoke(info);

            Effects.Add(new CardEffectInfo
            {
                cardEffectResolveType = resolveType,
                effectInfo = info
            });
            return this;
        }

        public CardBuilder AddSpecialEffectNumbers(
            string specialEffectId,
            EffectTargetEnum target,
            CardEffectResolveType resolveType,
            params NumberDef[] numbers)
        {
            var numList = new List<RNumberInfo>();
            if (numbers != null)
            {
                foreach (var n in numbers) numList.Add(n.ToRNumberInfo());
            }

            var info = new EffectInfo
            {
                effectName = "SpecialEffect",
                specialEffectString = specialEffectId,
                effectTargetEnum = target,
                cardEffectResolveType = resolveType,
                isPositive = true,
                effectNumberInfos = numList
            };

            Effects.Add(new CardEffectInfo
            {
                cardEffectResolveType = resolveType,
                effectInfo = info
            });
            return this;
        }

        public CardBuilder UpgradeNumbers(params NumberDef[] upgradedNumbers)
        {
            var upg = UpgradeInfo;
            upg.changeEffectNumber = true;
            var arr = new RNumberInfo[upgradedNumbers.Length];
            for (int i = 0; i < upgradedNumbers.Length; i++) arr[i] = upgradedNumbers[i].ToRNumberInfo();
            upg.effectNumberChangeInfo = new[] { new EffectNumberChangeInfo { effectIndex = 0, rNumberInfos = arr } };
            UpgradeInfo = upg;
            return this;
        }

        public CardBuilder UpgradeManaCost(params ColorE[] newCost)
        {
            var upg = UpgradeInfo;
            upg.changeCardCostMana = true;
            var arr = new ColorEArray[newCost.Length];
            for (int i = 0; i < newCost.Length; i++) arr[i] = new ColorEArray(newCost[i]);
            upg.cardManaCostColorEArrays = arr;
            UpgradeInfo = upg;
            return this;
        }

        public CardBuilder AddRawEffect(EffectInfo effectInfo, CardEffectResolveType resolveType = CardEffectResolveType.Cast)
        {
            Effects.Add(new CardEffectInfo
            {
                cardEffectResolveType = resolveType,
                effectInfo = effectInfo
            });
            return this;
        }

        public CardBuilder AddKeyword(string keywordName, int number = 0)
        {
            Keywords.Add(new CardKeyWordInfo(keywordName, number));
            return this;
        }

        public CardBuilder WithUpgrade(CardUpgradeInfo upgradeInfo)
        {
            UpgradeInfo = upgradeInfo;
            return this;
        }

        public CardSo BuildCardSo()
        {
            if (Colors.Count == 0)
            {
                Colors.Add(ColorE.Void);
            }

            var so = ScriptableObject.CreateInstance<CardSo>();
            so.name = CardName;
            so.cardName = CardName;
            so.hideFlags = HideFlags.DontUnloadUnusedAsset;

            if (CardArt != null)
            {
                so.cardArt = CardArt;
            }
            else if (!string.IsNullOrWhiteSpace(ArtFilePath))
            {
                so.cardArt = AssetLoader.LoadSpriteFromFile(ArtFilePath!);
            }

            if (so.cardArt == null)
            {
                so.cardArt = AssetLoader.CreatePlaceholderSprite(CardName, new Color(0.28f, 0.36f, 0.58f, 1f));
            }

            var cardInfo = new CardInfo
            {
                cardName = CardName,
                cardArtAlterName = "",
                rarity = Rarity,
                cardColorEs = Colors.ToArray(),
                cardManaCostColorEArrays = ManaCosts.ToArray(),
                cardKeyWordInfos = Keywords.ToArray(),
                cardEffectInfos = Effects.ToArray(),
                cardUpgradeInfo = UpgradeInfo
            };

            CardInfoField.SetValue(so, cardInfo);
            return so;
        }

        private static List<RNumberInfo> BuildNumberInfos(int[] numbers)
        {
            var list = new List<RNumberInfo>();
            if (numbers == null) return list;
            foreach (var n in numbers)
            {
                list.Add(new RNumberInfo(n, false, "Normal", Array.Empty<DiceUtilities.DiceInfo>()));
            }
            return list;
        }
    }
}
