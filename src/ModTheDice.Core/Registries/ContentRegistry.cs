using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Ability;
using Card;
using Combat.Enemy;
using Effects;
using GameData;
using HarmonyLib;
using Keyword;
using ModTheDice.Config;
using ModTheDice.Logging;
using ModTheDice.Models;
using ModTheDice.Modding;
using Relic;
using Relic.RelicEffects;
using SpecialState;
using UnityEngine;

namespace ModTheDice.Registries
{
    public sealed class RegisteredCardEntry
    {
        public CardBuilder? Builder { get; set; }
        public CardSo? PrebuiltSo { get; set; }
        public bool AddToRandomPool { get; set; } = true;
        public string? TargetCollectionName { get; set; }
        public string SourceModId { get; set; } = "Unknown";
    }

    public sealed class RegisteredRelicEntry
    {
        public RelicBuilder? Builder { get; set; }
        public RelicSo? PrebuiltSo { get; set; }
        public bool AddToStandardPool { get; set; } = true;
        public string SourceModId { get; set; } = "Unknown";
    }

    public sealed class RegisteredAbilityEntry
    {
        public AbilityBuilder? Builder { get; set; }
        public AbilitySo? PrebuiltSo { get; set; }
        public string SourceModId { get; set; } = "Unknown";
    }

    /// <summary>
    /// Central content registry mirroring Slay the Spire 2 BaseLib / ModelDb.
    /// Mods can register cards, relics, abilities, custom sprites, and custom logic types at any time
    /// during startup; entries are automatically injected into DICEOMANCER's managers once initialized.
    /// </summary>
    public sealed class ContentRegistry
    {
        public static ContentRegistry Instance { get; } = new ContentRegistry();

        private readonly List<RegisteredCardEntry> _cards = new List<RegisteredCardEntry>();
        private readonly List<RegisteredRelicEntry> _relics = new List<RegisteredRelicEntry>();
        private readonly List<RegisteredAbilityEntry> _abilities = new List<RegisteredAbilityEntry>();
        private readonly Dictionary<string, Sprite> _basicSprites = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        private readonly Dictionary<string, Sprite> _keywordSprites = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        private readonly Dictionary<string, CharacterEnemy> _enemyPrefabs = new Dictionary<string, CharacterEnemy>(StringComparer.Ordinal);
        private readonly List<(string CardName, Action<CardSo> Modifier, string SourceModId)> _cardModifiers = new List<(string, Action<CardSo>, string)>();
        private readonly List<(string RelicName, Action<RelicSo> Modifier, string SourceModId)> _relicModifiers = new List<(string, Action<RelicSo>, string)>();
        private readonly HashSet<(int ModifierIndex, int TargetInstanceId)> _appliedCardModifiers = new HashSet<(int, int)>();
        private readonly HashSet<(int ModifierIndex, int TargetInstanceId)> _appliedRelicModifiers = new HashSet<(int, int)>();
        private readonly HashSet<string> _autoRegisteredAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Cached private reflection handles for vanilla managers
        private static readonly FieldInfo CardDictAllField = AccessTools.Field(typeof(CardDataManager), "_allInGameCardSoDictionary");
        private static readonly FieldInfo CardDictRandomField = AccessTools.Field(typeof(CardDataManager), "_allInRandomPoolGameCardSoDictionary");
        private static readonly FieldInfo CardCollectionsDictField = AccessTools.Field(typeof(CardDataManager), "_cardDateCollectionDictionary");
        private static readonly FieldInfo CardColorCollectionsField = AccessTools.Field(typeof(CardDataManager), "_colorCardDateCollections");

        private static readonly FieldInfo RelicDictAllField = AccessTools.Field(typeof(RelicDataManager), "_allInGameRelicSo");
        private static readonly FieldInfo RelicDictStandardField = AccessTools.Field(typeof(RelicDataManager), "_allStandPoolRelicSo");
        private static readonly FieldInfo RelicCollectionsListField = AccessTools.Field(typeof(RelicDataManager), "_allRelicDataCollections");

        private static readonly FieldInfo AbilityAllField = AccessTools.Field(typeof(AbilityDataManager), "_allAbilitySos");
        private static readonly FieldInfo AbilityPlayerBuffField = AccessTools.Field(typeof(AbilityDataManager), "_allPlayerBuff");
        private static readonly FieldInfo AbilityPlayerDebuffField = AccessTools.Field(typeof(AbilityDataManager), "_allPlayerDeBuff");
        private static readonly FieldInfo AbilityEnemyBuffField = AccessTools.Field(typeof(AbilityDataManager), "_allEnemyBuff");
        private static readonly FieldInfo AbilityEnemyDebuffField = AccessTools.Field(typeof(AbilityDataManager), "_allEnemyDeBuff");

        private static readonly FieldInfo EnemyDictField = AccessTools.Field(typeof(DataManager), "_enemyDict");

        public IReadOnlyList<RegisteredCardEntry> RegisteredCards => _cards;
        public IReadOnlyList<RegisteredRelicEntry> RegisteredRelics => _relics;
        public IReadOnlyList<RegisteredAbilityEntry> RegisteredAbilities => _abilities;

        // ---- StS2 BaseLib Style Auto-Registration & Vanilla Content Modification ----
        public void AutoRegisterAssembly(Assembly assembly, LoadedMod mod)
        {
            var key = $"{mod.Id}:{assembly.FullName}";
            if (!_autoRegisteredAssemblies.Add(key)) return;

            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException rtle) { types = rtle.Types.Where(t => t != null).ToArray()!; }

            int cards = 0, relics = 0, keywords = 0, configs = 0;

            foreach (var t in types)
            {
                if (t.IsAbstract || t.IsInterface) continue;

                // 1. CustomCard auto-registration
                if (typeof(CustomCard).IsAssignableFrom(t))
                {
                    var attr = t.GetCustomAttribute<DiceCardAttribute>();
                    if (attr != null && attr.DisableAutoRegister) continue;
                    var model = (CustomCard)Activator.CreateInstance(t);
                    RegisterCustomCard(model, attr, mod);
                    cards++;
                }
                // 2. CustomRelic auto-registration
                else if (typeof(CustomRelic).IsAssignableFrom(t))
                {
                    var attr = t.GetCustomAttribute<DiceRelicAttribute>();
                    if (attr != null && attr.DisableAutoRegister) continue;
                    var model = (CustomRelic)Activator.CreateInstance(t);
                    RegisterCustomRelic(model, attr, mod);
                    relics++;
                }
                // 3. CustomKeyword auto-registration
                else if (typeof(CustomKeyword).IsAssignableFrom(t))
                {
                    var attr = t.GetCustomAttribute<DiceKeywordAttribute>();
                    if (attr != null && attr.DisableAutoRegister) continue;
                    RegisterCustomKeyword(t, attr, mod);
                    keywords++;
                }
                // 4. ModConfig auto-registration
                else if (typeof(ModConfig).IsAssignableFrom(t))
                {
                    if (!ModConfigRegistry.TryGet(mod.Id, out _))
                    {
                        var cfg = (ModConfig)Activator.CreateInstance(t);
                        ModConfigRegistry.Register(mod.Id, cfg);
                        configs++;
                    }
                }
            }

            if (cards + relics + keywords + configs > 0)
            {
                ModLog.Info($"Auto-registered {cards} CustomCard(s), {relics} CustomRelic(s), {keywords} CustomKeyword(s), {configs} ModConfig(s).", mod.Id);
            }
        }

        public void RegisterCustomCard(CustomCard model, DiceCardAttribute? attr = null, LoadedMod? mod = null)
        {
            attr ??= model.GetType().GetCustomAttribute<DiceCardAttribute>();
            var id = !string.IsNullOrWhiteSpace(attr?.Id) ? attr!.Id! : model.CardId;
            var internalEffectId = CustomCard.GetInternalEffectId(id);

            ModTypeResolver.RegisterEffectFactory(internalEffectId, () => new CustomCardEffectProxy(model));
            var builder = model.BuildDefinition(attr, mod);
            RegisterCard(builder, mod?.Id ?? "Mod");
        }

        public void RegisterCustomRelic(CustomRelic model, DiceRelicAttribute? attr = null, LoadedMod? mod = null)
        {
            attr ??= model.GetType().GetCustomAttribute<DiceRelicAttribute>();
            var id = !string.IsNullOrWhiteSpace(attr?.Id) ? attr!.Id! : model.RelicId;

            ModTypeResolver.RegisterRelicFactory(id, () => new CustomRelicProxy(model));
            var builder = model.BuildDefinition(attr, mod);
            RegisterRelic(builder, mod?.Id ?? "Mod");
        }

        public void RegisterCustomKeyword(Type keywordType, DiceKeywordAttribute? attr = null, LoadedMod? mod = null)
        {
            attr ??= keywordType.GetCustomAttribute<DiceKeywordAttribute>();
            var id = !string.IsNullOrWhiteSpace(attr?.Id) ? attr!.Id! : keywordType.Name;
            ModTypeResolver.RegisterKeyword(id, keywordType);
            KeywordRegistry.Register(new RegisteredKeywordMeta
            {
                KeywordId = id,
                KeywordType = keywordType,
                HasNumber = attr?.HasNumber ?? false,
                IsUnique = attr?.IsUnique ?? true,
                IconString = attr?.IconString,
                SourceModId = mod?.Id ?? "Mod"
            });
        }

        /// <summary>
        /// Modifies an existing vanilla or modded CardSo in place without writing manual Harmony patches.
        /// Guaranteed to execute at most once per CardSo instance even across multiple scene loads.
        /// </summary>
        public void ModifyCard(string cardName, Action<CardSo> modifier, string sourceModId = "Mod")
        {
            int idx = _cardModifiers.Count;
            _cardModifiers.Add((cardName, modifier, sourceModId));
            if (CardDataManager.Instance != null)
            {
                var so = CardDataManager.Instance.GetCardSoByName(cardName);
                if (so != null && so.cardName != "EmptyCard" && _appliedCardModifiers.Add((idx, so.GetInstanceID())))
                {
                    modifier(so);
                }
            }
        }

        /// <summary>
        /// Modifies an existing vanilla or modded RelicSo in place without writing manual Harmony patches.
        /// Guaranteed to execute at most once per RelicSo instance even across multiple scene loads.
        /// </summary>
        public void ModifyRelic(string relicName, Action<RelicSo> modifier, string sourceModId = "Mod")
        {
            int idx = _relicModifiers.Count;
            _relicModifiers.Add((relicName, modifier, sourceModId));
            var mgr = DataManager.Instance?.GetRelicDataManager();
            var so = mgr?.GetRelicSo(relicName);
            if (so != null && _appliedRelicModifiers.Add((idx, so.GetInstanceID())))
            {
                modifier(so);
            }
        }

        // ---- Logic Factory Shortcuts ----
        public void RegisterEffect<T>(string effectId) where T : EffectBase => ModTypeResolver.RegisterEffect<T>(effectId);
        public void RegisterRelicLogic<T>(string relicName) where T : RelicBase => ModTypeResolver.RegisterRelicLogic<T>(relicName);
        public void RegisterKeyword<T>(string keywordName) where T : CardKeyword => ModTypeResolver.RegisterKeyword<T>(keywordName);
        public void RegisterEnemyIntention<T>(string intentionName) where T : Combat.Enemy.EnemyIntention.EnemyIntentionBase => ModTypeResolver.RegisterEnemyIntention<T>(intentionName);
        public void RegisterSpecialState<T>(string stateName) where T : SpecialStateEffectBase => ModTypeResolver.RegisterSpecialState<T>(stateName);
        public void RegisterAbilityTrigger<T>(string triggerName) where T : UnityEngine.Component => ModTypeResolver.RegisterAbilityTrigger<T>(triggerName);

        // ---- Content Registration ----
        public void RegisterCard(CardBuilder builder, string sourceModId = "Mod")
        {
            var entry = new RegisteredCardEntry
            {
                Builder = builder,
                AddToRandomPool = builder.AddToRandomPool,
                TargetCollectionName = builder.TargetCollectionName,
                SourceModId = sourceModId
            };
            _cards.Add(entry);
            ModLog.Debug($"Queued custom card '{builder.CardName}'", sourceModId);

            if (CardDataManager.Instance != null)
            {
                InjectSingleCard(CardDataManager.Instance, entry);
            }
        }

        public void RegisterCard(CardSo cardSo, bool addToRandomPool = true, string? targetCollectionName = null, string sourceModId = "Mod")
        {
            var entry = new RegisteredCardEntry
            {
                PrebuiltSo = cardSo,
                AddToRandomPool = addToRandomPool,
                TargetCollectionName = targetCollectionName,
                SourceModId = sourceModId
            };
            _cards.Add(entry);

            if (CardDataManager.Instance != null)
            {
                InjectSingleCard(CardDataManager.Instance, entry);
            }
        }

        public void RegisterRelic(RelicBuilder builder, string sourceModId = "Mod")
        {
            var entry = new RegisteredRelicEntry
            {
                Builder = builder,
                AddToStandardPool = builder.AddToStandardPool,
                SourceModId = sourceModId
            };
            _relics.Add(entry);
            ModLog.Debug($"Queued custom relic '{builder.RelicName}'", sourceModId);

            if (DataManager.Instance != null && DataManager.Instance.GetRelicDataManager() != null)
            {
                InjectSingleRelic(DataManager.Instance.GetRelicDataManager(), entry);
            }
        }

        public void RegisterRelic(RelicSo relicSo, bool addToStandardPool = true, string sourceModId = "Mod")
        {
            var entry = new RegisteredRelicEntry
            {
                PrebuiltSo = relicSo,
                AddToStandardPool = addToStandardPool,
                SourceModId = sourceModId
            };
            _relics.Add(entry);

            if (DataManager.Instance != null && DataManager.Instance.GetRelicDataManager() != null)
            {
                InjectSingleRelic(DataManager.Instance.GetRelicDataManager(), entry);
            }
        }

        public void RegisterAbility(AbilityBuilder builder, string sourceModId = "Mod")
        {
            var entry = new RegisteredAbilityEntry
            {
                Builder = builder,
                SourceModId = sourceModId
            };
            _abilities.Add(entry);
            ModLog.Debug($"Queued custom ability '{builder.AbilityName}'", sourceModId);

            if (DataManager.Instance != null && DataManager.Instance.GetAbilityDataManager() != null)
            {
                InjectSingleAbility(DataManager.Instance.GetAbilityDataManager(), entry);
            }
        }

        public void RegisterBasicIconSprite(string spriteName, Sprite sprite)
        {
            _basicSprites[spriteName] = sprite;
            if (DataManager.Instance?.basicIconAssetRefSo?.SpriteDict != null)
            {
                DataManager.Instance.basicIconAssetRefSo.SpriteDict[spriteName] = sprite;
            }
        }

        public void RegisterKeywordIconSprite(string spriteName, Sprite sprite)
        {
            _keywordSprites[spriteName] = sprite;
            if (DataManager.Instance?.keywordIcons?.SpriteDict != null)
            {
                DataManager.Instance.keywordIcons.SpriteDict[spriteName] = sprite;
            }
        }

        public void RegisterEnemyPrefab(string enemyName, CharacterEnemy prefab)
        {
            _enemyPrefabs[enemyName] = prefab;
            if (DataManager.Instance != null)
            {
                var dict = EnemyDictField?.GetValue(DataManager.Instance) as Dictionary<string, CharacterEnemy>;
                if (dict != null) dict[enemyName] = prefab;
            }
        }

        // ---- Internal Injection Invoked by DataInjectionPatches ----
        internal void InjectAllCards(CardDataManager manager)
        {
            int count = 0;
            foreach (var entry in _cards)
            {
                if (InjectSingleCard(manager, entry)) count++;
            }

            for (int i = 0; i < _cardModifiers.Count; i++)
            {
                var (cardName, modifier, modId) = _cardModifiers[i];
                try
                {
                    var allDict = CardDictAllField?.GetValue(manager) as Dictionary<string, CardSo>;
                    if (allDict != null && allDict.TryGetValue(cardName, out var so) && so != null)
                    {
                        if (_appliedCardModifiers.Add((i, so.GetInstanceID())))
                        {
                            modifier(so);
                        }
                    }
                }
                catch (Exception ex)
                {
                    ModLog.Error(ex, $"ModifyCard('{cardName}') failed", modId);
                }
            }

            if (count > 0)
            {
                ModLog.Info($"Injected {count} custom card(s) into CardDataManager.");
            }
        }

        private bool InjectSingleCard(CardDataManager manager, RegisteredCardEntry entry)
        {
            try
            {
                var so = entry.PrebuiltSo ?? (entry.PrebuiltSo = entry.Builder?.BuildCardSo());
                if (so == null || string.IsNullOrWhiteSpace(so.cardName)) return false;

                var allDict = CardDictAllField?.GetValue(manager) as Dictionary<string, CardSo>;
                var randDict = CardDictRandomField?.GetValue(manager) as Dictionary<string, CardSo>;
                var colDict = CardCollectionsDictField?.GetValue(manager) as Dictionary<string, CardDateCollection>;
                var colorCols = CardColorCollectionsField?.GetValue(manager) as List<CardDateCollection>;

                if (allDict != null) allDict[so.cardName] = so;
                if (entry.AddToRandomPool && randDict != null) randDict[so.cardName] = so;

                // Append to matching CardDateCollection so loot pools & encyclopedia can discover it
                CardDateCollection? targetCol = null;
                if (!string.IsNullOrWhiteSpace(entry.TargetCollectionName) &&
                    colDict != null &&
                    colDict.TryGetValue(entry.TargetCollectionName!, out var explicitCol))
                {
                    targetCol = explicitCol;
                }
                else if (entry.AddToRandomPool && colorCols != null)
                {
                    var cardColors = so.CardInfo.cardColorEs ?? Array.Empty<ColorE>();
                    targetCol = colorCols.FirstOrDefault(c =>
                        c.isInRandomPool &&
                        c.colorEs != null &&
                        cardColors.Length > 0 &&
                        cardColors.All(cc => c.colorEs.Contains(cc)));
                }

                if (targetCol != null)
                {
                    AppendCardToCollection(targetCol, so);
                }

                return true;
            }
            catch (Exception ex)
            {
                ModLog.Error(ex, $"Failed injecting custom card from '{entry.SourceModId}'");
                return false;
            }
        }

        private static void AppendCardToCollection(CardDateCollection col, CardSo cardSo)
        {
            var rarity = cardSo.CardInfo.rarity;
            if (rarity == Rarity.Rare)
            {
                col.rareCards = AppendUnique(col.rareCards, cardSo);
            }
            else if (rarity == Rarity.Uncommon)
            {
                col.unCommonCards = AppendUnique(col.unCommonCards, cardSo);
            }
            else
            {
                col.commonCards = AppendUnique(col.commonCards, cardSo);
            }
        }

        internal void InjectAllRelics(RelicDataManager manager)
        {
            int count = 0;
            foreach (var entry in _relics)
            {
                if (InjectSingleRelic(manager, entry)) count++;
            }

            for (int i = 0; i < _relicModifiers.Count; i++)
            {
                var (relicName, modifier, modId) = _relicModifiers[i];
                try
                {
                    var so = manager.GetRelicSo(relicName);
                    if (so != null && _appliedRelicModifiers.Add((i, so.GetInstanceID())))
                    {
                        modifier(so);
                    }
                }
                catch (Exception ex)
                {
                    ModLog.Error(ex, $"ModifyRelic('{relicName}') failed", modId);
                }
            }

            if (count > 0)
            {
                ModLog.Info($"Injected {count} custom relic(s) into RelicDataManager.");
            }
        }

        private bool InjectSingleRelic(RelicDataManager manager, RegisteredRelicEntry entry)
        {
            try
            {
                var so = entry.PrebuiltSo ?? (entry.PrebuiltSo = entry.Builder?.BuildRelicSo());
                if (so == null || so.relicInfo == null || string.IsNullOrWhiteSpace(so.relicInfo.relicName)) return false;

                var allDict = RelicDictAllField?.GetValue(manager) as Dictionary<string, RelicSo>;
                var standDict = RelicDictStandardField?.GetValue(manager) as Dictionary<string, RelicSo>;
                var collections = RelicCollectionsListField?.GetValue(manager) as List<RelicDataCollection>;

                var name = so.relicInfo.relicName;
                if (allDict != null) allDict[name] = so;
                if (entry.AddToStandardPool && standDict != null) standDict[name] = so;

                if (entry.AddToStandardPool && collections != null)
                {
                    var colors = so.relicInfo.relicColors ?? Array.Empty<ColorE>();
                    var colType = colors.Length == 0 ? RelicDataCollectionType.Standard : RelicDataCollectionType.Colored;

                    var matching = collections.FirstOrDefault(c =>
                        !c.requireUnlock &&
                        c.relicDataCollectionType == colType &&
                        c.rarity == so.relicInfo.relicRarity &&
                        ColorsMatch(c.colorEs, colors));

                    if (matching != null)
                    {
                        matching.relicSos = AppendUnique(matching.relicSos, so);
                    }
                    else
                    {
                        collections.Add(new RelicDataCollection
                        {
                            relicDataCollectionType = colType,
                            requireUnlock = false,
                            unlockUpgradeName = "",
                            colorEs = colors,
                            rarity = so.relicInfo.relicRarity,
                            relicSos = new[] { so }
                        });
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                ModLog.Error(ex, $"Failed injecting custom relic from '{entry.SourceModId}'");
                return false;
            }
        }

        internal void InjectAllAbilities(AbilityDataManager manager)
        {
            int count = 0;
            foreach (var entry in _abilities)
            {
                if (InjectSingleAbility(manager, entry)) count++;
            }
            if (count > 0)
            {
                ModLog.Info($"Injected {count} custom ability(s) into AbilityDataManager.");
            }
        }

        private bool InjectSingleAbility(AbilityDataManager manager, RegisteredAbilityEntry entry)
        {
            try
            {
                var so = entry.PrebuiltSo ?? (entry.PrebuiltSo = entry.Builder?.BuildAbilitySo());
                if (so == null || so.abilityInfo == null || string.IsNullOrWhiteSpace(so.abilityInfo.abilityName)) return false;

                var name = so.abilityInfo.abilityName;
                var all = AbilityAllField?.GetValue(manager) as Dictionary<string, AbilitySo>;
                if (all != null) all[name] = so;

                var pBuff = AbilityPlayerBuffField?.GetValue(manager) as Dictionary<string, AbilitySo>;
                var pDebuff = AbilityPlayerDebuffField?.GetValue(manager) as Dictionary<string, AbilitySo>;
                var eBuff = AbilityEnemyBuffField?.GetValue(manager) as Dictionary<string, AbilitySo>;
                var eDebuff = AbilityEnemyDebuffField?.GetValue(manager) as Dictionary<string, AbilitySo>;

                bool isBuff = so.abilityInfo.abilityType.ToString().IndexOf("DeBuff", StringComparison.OrdinalIgnoreCase) < 0 &&
                              so.abilityInfo.abilityType.ToString().IndexOf("Debuff", StringComparison.OrdinalIgnoreCase) < 0;

                if (so.isInRandomPool)
                {
                    bool forPlayer = so.abilityOwnerShip == AbilityOwnerShip.Player || so.abilityOwnerShip == AbilityOwnerShip.All;
                    bool forEnemy = so.abilityOwnerShip == AbilityOwnerShip.Enemy || so.abilityOwnerShip == AbilityOwnerShip.All;

                    if (isBuff)
                    {
                        if (forPlayer && pBuff != null) pBuff[name] = so;
                        if (forEnemy && eBuff != null) eBuff[name] = so;
                    }
                    else
                    {
                        if (forPlayer && pDebuff != null) pDebuff[name] = so;
                        if (forEnemy && eDebuff != null) eDebuff[name] = so;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                ModLog.Error(ex, $"Failed injecting custom ability from '{entry.SourceModId}'");
                return false;
            }
        }

        internal void InjectAssetsAndEnemies(DataManager manager)
        {
            if (manager.basicIconAssetRefSo?.SpriteDict != null)
            {
                foreach (var kv in _basicSprites)
                {
                    manager.basicIconAssetRefSo.SpriteDict[kv.Key] = kv.Value;
                }
            }

            if (manager.keywordIcons?.SpriteDict != null)
            {
                foreach (var kv in _keywordSprites)
                {
                    manager.keywordIcons.SpriteDict[kv.Key] = kv.Value;
                }
            }

            if (_enemyPrefabs.Count > 0)
            {
                var enemyDict = EnemyDictField?.GetValue(manager) as Dictionary<string, CharacterEnemy>;
                if (enemyDict != null)
                {
                    foreach (var kv in _enemyPrefabs)
                    {
                        enemyDict[kv.Key] = kv.Value;
                    }
                }
            }
        }

        private static T[] AppendUnique<T>(T[]? source, T item) where T : class
        {
            if (source == null || source.Length == 0) return new[] { item };
            if (source.Contains(item)) return source;
            var arr = new T[source.Length + 1];
            Array.Copy(source, arr, source.Length);
            arr[source.Length] = item;
            return arr;
        }

        private static bool ColorsMatch(ColorE[]? a, ColorE[]? b)
        {
            int alen = a?.Length ?? 0;
            int blen = b?.Length ?? 0;
            if (alen != blen) return false;
            if (alen == 0) return true;
            return a!.All(c => b!.Contains(c));
        }
    }
}
