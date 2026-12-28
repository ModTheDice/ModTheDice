using System;
using System.Collections.Generic;
using System.IO;
using Card;
using Effects;
using ModTheDice.Logging;
using ModTheDice.Modding;
using Newtonsoft.Json;
using Relic;

namespace ModTheDice.Registries
{
    public sealed class JsonCardEffectDef
    {
        [JsonProperty("effect")] public string Effect { get; set; } = "DealDamage";
        [JsonProperty("special_effect")] public string? SpecialEffect { get; set; }
        [JsonProperty("target")] public string Target { get; set; } = "TargetOpponent";
        [JsonProperty("resolve")] public string Resolve { get; set; } = "Cast";
        [JsonProperty("numbers")] public int[] Numbers { get; set; } = Array.Empty<int>();
        [JsonProperty("ability_name")] public string? AbilityName { get; set; }
        [JsonProperty("card_name")] public string? CardName { get; set; }
        [JsonProperty("mana_string")] public string? ManaString { get; set; }
    }

    public sealed class JsonCardKeywordDef
    {
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("number")] public int Number { get; set; } = 0;
    }

    public sealed class JsonCardDef
    {
        [JsonProperty("id")] public string Id { get; set; } = "";
        [JsonProperty("rarity")] public string Rarity { get; set; } = "Normal";
        [JsonProperty("colors")] public string[] Colors { get; set; } = new[] { "Red" };
        [JsonProperty("mana_cost")] public string[] ManaCost { get; set; } = new[] { "Red" };
        [JsonProperty("art")] public string? Art { get; set; }
        [JsonProperty("in_random_pool")] public bool InRandomPool { get; set; } = true;
        [JsonProperty("collection")] public string? Collection { get; set; }
        [JsonProperty("effects")] public List<JsonCardEffectDef> Effects { get; set; } = new List<JsonCardEffectDef>();
        [JsonProperty("keywords")] public List<JsonCardKeywordDef> Keywords { get; set; } = new List<JsonCardKeywordDef>();
    }

    public sealed class JsonRelicDef
    {
        [JsonProperty("id")] public string Id { get; set; } = "";
        [JsonProperty("rarity")] public string Rarity { get; set; } = "Normal";
        [JsonProperty("main_type")] public string MainType { get; set; } = "NoChargeTrigger";
        [JsonProperty("colors")] public string[] Colors { get; set; } = Array.Empty<string>();
        [JsonProperty("icon")] public string? Icon { get; set; }
        [JsonProperty("is_special")] public bool IsSpecial { get; set; } = false;
        [JsonProperty("use_special_des_key")] public bool UseSpecialDesKey { get; set; } = false;
        [JsonProperty("required_charge")] public int RequiredCharge { get; set; } = 0;
        [JsonProperty("in_standard_pool")] public bool InStandardPool { get; set; } = true;
        [JsonProperty("trigger")] public string? Trigger { get; set; }
        [JsonProperty("effects")] public List<JsonCardEffectDef> Effects { get; set; } = new List<JsonCardEffectDef>();
    }

    /// <summary>
    /// Data-driven JSON+PNG content loader allowing zero-code content packs under Mods/&lt;ModID&gt;/content/.
    /// </summary>
    public static class JsonContentLoader
    {
        public static void LoadModContentFolder(LoadedMod mod)
        {
            var contentDir = Path.Combine(mod.DirectoryPath, "content");
            if (!Directory.Exists(contentDir)) return;

            LoadCards(mod, Path.Combine(contentDir, "cards"));
            LoadRelics(mod, Path.Combine(contentDir, "relics"));
        }

        private static void LoadCards(LoadedMod mod, string cardsDir)
        {
            if (!Directory.Exists(cardsDir)) return;
            foreach (var file in Directory.GetFiles(cardsDir, "*.json", SearchOption.AllDirectories))
            {
                try
                {
                    var def = JsonConvert.DeserializeObject<JsonCardDef>(File.ReadAllText(file));
                    if (def == null || string.IsNullOrWhiteSpace(def.Id)) continue;

                    var builder = CardBuilder.Create(def.Id)
                        .WithRarity(ParseEnum(def.Rarity, Rarity.Normal))
                        .WithColors(ParseColorArray(def.Colors))
                        .WithManaCost(ParseColorArray(def.ManaCost))
                        .InRandomPool(def.InRandomPool);

                    if (!string.IsNullOrWhiteSpace(def.Collection))
                        builder.InCollection(def.Collection!);

                    if (!string.IsNullOrWhiteSpace(def.Art))
                        builder.WithArtFile(mod.GetAssetPath(def.Art!));

                    foreach (var eff in def.Effects)
                    {
                        var target = ParseEnum(eff.Target, EffectTargetEnum.TargetOpponent);
                        var resolve = ParseEnum(eff.Resolve, CardEffectResolveType.Cast);

                        if (!string.IsNullOrWhiteSpace(eff.SpecialEffect))
                        {
                            builder.AddSpecialEffect(eff.SpecialEffect!, target, resolve, info =>
                            {
                                if (!string.IsNullOrWhiteSpace(eff.AbilityName)) { info.abilityName = eff.AbilityName; info.specialEffectHasAbility = true; }
                                if (!string.IsNullOrWhiteSpace(eff.CardName)) { info.cardName = eff.CardName; info.specialEffectHasCard = true; }
                                if (!string.IsNullOrWhiteSpace(eff.ManaString)) { info.manaString = eff.ManaString; info.specialEffectHasManaString = true; }
                            }, eff.Numbers);
                        }
                        else
                        {
                            builder.AddEffect(eff.Effect, target, resolve, eff.Numbers);
                        }
                    }

                    foreach (var kw in def.Keywords)
                    {
                        if (!string.IsNullOrWhiteSpace(kw.Name))
                            builder.AddKeyword(kw.Name, kw.Number);
                    }

                    ContentRegistry.Instance.RegisterCard(builder, mod.Id);
                    ModLog.Debug($"Loaded JSON card '{def.Id}' from {Path.GetFileName(file)}", mod.Id);
                }
                catch (Exception ex)
                {
                    ModLog.Error(ex, $"Failed to load JSON card '{file}'", mod.Id);
                }
            }
        }

        private static void LoadRelics(LoadedMod mod, string relicsDir)
        {
            if (!Directory.Exists(relicsDir)) return;
            foreach (var file in Directory.GetFiles(relicsDir, "*.json", SearchOption.AllDirectories))
            {
                try
                {
                    var def = JsonConvert.DeserializeObject<JsonRelicDef>(File.ReadAllText(file));
                    if (def == null || string.IsNullOrWhiteSpace(def.Id)) continue;

                    var builder = RelicBuilder.Create(def.Id)
                        .WithRarity(ParseEnum(def.Rarity, Rarity.Normal))
                        .WithMainType(ParseEnum(def.MainType, RelicMainType.NoChargeTrigger))
                        .WithColors(ParseColorArray(def.Colors))
                        .WithCharge(def.RequiredCharge)
                        .InStandardPool(def.InStandardPool);

                    if (def.IsSpecial)
                        builder.WithSpecialRelicLogic(def.UseSpecialDesKey);

                    if (!string.IsNullOrWhiteSpace(def.Icon))
                        builder.WithIconFile(mod.GetAssetPath(def.Icon!));

                    if (!string.IsNullOrWhiteSpace(def.Trigger) && def.Effects.Count > 0)
                    {
                        var effInfos = new List<EffectInfo>();
                        foreach (var eff in def.Effects)
                        {
                            var nums = new List<RNumberInfo>();
                            foreach (var n in eff.Numbers)
                                nums.Add(new RNumberInfo(n, false, "Normal", Array.Empty<DiceUtilities.DiceInfo>()));

                            effInfos.Add(new EffectInfo
                            {
                                effectName = string.IsNullOrWhiteSpace(eff.SpecialEffect) ? eff.Effect : "SpecialEffect",
                                specialEffectString = eff.SpecialEffect ?? "",
                                effectTargetEnum = ParseEnum(eff.Target, EffectTargetEnum.Self),
                                isPositive = true,
                                effectNumberInfos = nums
                            });
                        }
                        builder.WithMainTriggerEffect(def.Trigger!, effInfos.ToArray());
                    }

                    ContentRegistry.Instance.RegisterRelic(builder, mod.Id);
                    ModLog.Debug($"Loaded JSON relic '{def.Id}' from {Path.GetFileName(file)}", mod.Id);
                }
                catch (Exception ex)
                {
                    ModLog.Error(ex, $"Failed to load JSON relic '{file}'", mod.Id);
                }
            }
        }

        private static TEnum ParseEnum<TEnum>(string? value, TEnum fallback) where TEnum : struct
        {
            return !string.IsNullOrWhiteSpace(value) && Enum.TryParse<TEnum>(value, true, out var parsed)
                ? parsed
                : fallback;
        }

        private static ColorE[] ParseColorArray(string[]? values)
        {
            if (values == null || values.Length == 0) return Array.Empty<ColorE>();
            var list = new List<ColorE>(values.Length);
            foreach (var v in values)
            {
                if (Enum.TryParse<ColorE>(v, true, out var c)) list.Add(c);
            }
            return list.ToArray();
        }
    }
}
