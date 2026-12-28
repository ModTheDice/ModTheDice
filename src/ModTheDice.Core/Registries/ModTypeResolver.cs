using System;
using System.Collections.Generic;
using Combat.Enemy.EnemyIntention;
using Effects;
using Keyword;
using ModTheDice.Logging;
using Relic.RelicEffects;
using SpecialState;

namespace ModTheDice.Registries
{
    /// <summary>
    /// Sentinel type returned by ResolveType when a key maps to a custom factory delegate
    /// (used by single-file CustomCard / CustomRelic proxies).
    /// </summary>
    internal sealed class CustomFactorySentinel { }

    /// <summary>
    /// Unified cross-assembly type and factory registry that bridges DICEOMANCER's 7 internal
    /// System.Type.GetType(...) + Activator.CreateInstance(...) reflection factories to external Mod assemblies.
    /// </summary>
    public static class ModTypeResolver
    {
        private static readonly Dictionary<string, Type> RegisteredTypes = new Dictionary<string, Type>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Type> CaseInsensitiveFallback = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, Func<object>> RegisteredFactories = new Dictionary<string, Func<object>>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Func<object>> CaseInsensitiveFactories = new Dictionary<string, Func<object>>(StringComparer.OrdinalIgnoreCase);

        [ThreadStatic]
        private static Func<object>? _pendingFactory;

        public static void RegisterEffect<T>(string effectId) where T : EffectBase
        {
            RegisterEffect(effectId, typeof(T));
        }

        public static void RegisterEffect(string effectId, Type effectType)
        {
            if (!typeof(EffectBase).IsAssignableFrom(effectType))
                throw new ArgumentException($"{effectType.FullName} must inherit from Effects.EffectBase");

            RegisterAliases(effectType, GetEffectAliases(effectId, effectType));
            ModLog.Debug($"Registered custom Effect '{effectId}' -> {effectType.FullName}");
        }

        public static void RegisterEffectFactory(string effectId, Func<EffectBase> factory)
        {
            var keys = new[]
            {
                effectId,
                $"Effects.{effectId}",
                $"Effects.Effect{effectId}",
                $"Effects.Special.CardEffect.{effectId}",
                $"Effects.Special.CardEffect.EffectSpEffect{effectId}",
                $"Effects.Special.AbilityEffect.{effectId}",
                $"Effects.Special.AbilityEffect.EffectSpAbility{effectId}"
            };
            RegisterFactoryAliases(() => factory(), keys);
            ModLog.Debug($"Registered custom Effect factory '{effectId}'");
        }

        public static void RegisterRelicLogic<T>(string relicName) where T : RelicBase
        {
            RegisterRelicLogic(relicName, typeof(T));
        }

        public static void RegisterRelicLogic(string relicName, Type relicType)
        {
            if (!typeof(RelicBase).IsAssignableFrom(relicType))
                throw new ArgumentException($"{relicType.FullName} must inherit from Relic.RelicEffects.RelicBase");

            RegisterAliases(relicType, new[]
            {
                relicName,
                $"Relic.RelicEffects.{relicName}",
                $"Relic.RelicEffects.Relic{relicName}",
                relicType.Name,
                relicType.FullName ?? relicType.Name
            });
            ModLog.Debug($"Registered custom RelicLogic '{relicName}' -> {relicType.FullName}");
        }

        public static void RegisterRelicFactory(string relicName, Func<RelicBase> factory)
        {
            var keys = new[]
            {
                relicName,
                $"Relic.RelicEffects.{relicName}",
                $"Relic.RelicEffects.Relic{relicName}"
            };
            RegisterFactoryAliases(() => factory(), keys);
            ModLog.Debug($"Registered custom Relic factory '{relicName}'");
        }

        public static void RegisterKeyword<T>(string keywordName) where T : CardKeyword
        {
            RegisterKeyword(keywordName, typeof(T));
        }

        public static void RegisterKeyword(string keywordName, Type keywordType)
        {
            if (!typeof(CardKeyword).IsAssignableFrom(keywordType))
                throw new ArgumentException($"{keywordType.FullName} must inherit from Keyword.CardKeyword");

            RegisterAliases(keywordType, new[]
            {
                keywordName,
                $"Keyword.CardKeyword{keywordName}",
                $"Keyword.{keywordName}",
                keywordType.Name,
                keywordType.FullName ?? keywordType.Name
            });
            ModLog.Debug($"Registered custom CardKeyword '{keywordName}' -> {keywordType.FullName}");
        }

        public static void RegisterEnemyIntention<T>(string intentionName) where T : EnemyIntentionBase
        {
            RegisterEnemyIntention(intentionName, typeof(T));
        }

        public static void RegisterEnemyIntention(string intentionName, Type intentionType)
        {
            if (!typeof(EnemyIntentionBase).IsAssignableFrom(intentionType))
                throw new ArgumentException($"{intentionType.FullName} must inherit from EnemyIntentionBase");

            RegisterAliases(intentionType, new[]
            {
                intentionName,
                $"Combat.Enemy.EnemyIntention.EnemyIntention{intentionName}",
                $"Combat.Enemy.EnemyIntention.{intentionName}",
                intentionType.Name,
                intentionType.FullName ?? intentionType.Name
            });
            ModLog.Debug($"Registered custom EnemyIntention '{intentionName}' -> {intentionType.FullName}");
        }

        public static void RegisterSpecialState<T>(string stateName) where T : SpecialStateEffectBase
        {
            RegisterSpecialState(stateName, typeof(T));
        }

        public static void RegisterSpecialState(string stateName, Type stateType)
        {
            if (!typeof(SpecialStateEffectBase).IsAssignableFrom(stateType))
                throw new ArgumentException($"{stateType.FullName} must inherit from SpecialStateEffectBase");

            RegisterAliases(stateType, new[]
            {
                stateName,
                $"SpecialState.SpecialStateEffect{stateName}",
                $"SpecialState.{stateName}",
                stateType.Name,
                stateType.FullName ?? stateType.Name
            });
            ModLog.Debug($"Registered custom SpecialState '{stateName}' -> {stateType.FullName}");
        }

        public static void RegisterAbilityTrigger<T>(string triggerName) where T : UnityEngine.Component
        {
            RegisterAbilityTrigger(triggerName, typeof(T));
        }

        public static void RegisterAbilityTrigger(string triggerName, Type triggerType)
        {
            if (!typeof(UnityEngine.Component).IsAssignableFrom(triggerType))
                throw new ArgumentException($"{triggerType.FullName} must inherit from UnityEngine.Component");

            RegisterAliases(triggerType, new[]
            {
                triggerName,
                $"Ability.{triggerName}",
                triggerType.Name,
                triggerType.FullName ?? triggerType.Name
            });
            ModLog.Debug($"Registered custom AbilityTrigger '{triggerName}' -> {triggerType.FullName}");
        }

        public static void RegisterRawType(string lookupKey, Type type)
        {
            RegisteredTypes[lookupKey] = type;
            CaseInsensitiveFallback[lookupKey] = type;
        }

        public static bool HasResolution(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            return RegisteredFactories.ContainsKey(key) ||
                   CaseInsensitiveFactories.ContainsKey(key) ||
                   RegisteredTypes.ContainsKey(key) ||
                   CaseInsensitiveFallback.ContainsKey(key) ||
                   typeof(Utilities.GameManager).Assembly.GetType(key, false) != null;
        }

        private static string[] GetEffectAliases(string effectId, Type effectType) => new[]
        {
            effectId,
            $"Effects.{effectId}",
            $"Effects.Effect{effectId}",
            $"Effects.Special.CardEffect.{effectId}",
            $"Effects.Special.CardEffect.EffectSpEffect{effectId}",
            $"Effects.Special.AbilityEffect.{effectId}",
            $"Effects.Special.AbilityEffect.EffectSpAbility{effectId}",
            effectType.Name,
            effectType.FullName ?? effectType.Name
        };

        private static void RegisterAliases(Type type, IEnumerable<string> keys)
        {
            foreach (var key in keys)
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                RegisteredTypes[key] = type;
                CaseInsensitiveFallback[key] = type;
            }
        }

        private static void RegisterFactoryAliases(Func<object> factory, IEnumerable<string> keys)
        {
            foreach (var key in keys)
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                RegisteredFactories[key] = factory;
                CaseInsensitiveFactories[key] = factory;
            }
        }

        /// <summary>
        /// Drop-in replacement for System.Type.GetType(string) injected via Harmony Transpiler.
        /// </summary>
        public static Type? ResolveType(string? typeName)
        {
            _pendingFactory = null;
            if (string.IsNullOrEmpty(typeName)) return null;

            if (RegisteredFactories.TryGetValue(typeName!, out var exactFactory))
            {
                _pendingFactory = exactFactory;
                return typeof(CustomFactorySentinel);
            }

            if (CaseInsensitiveFactories.TryGetValue(typeName!, out var ciFactory))
            {
                _pendingFactory = ciFactory;
                return typeof(CustomFactorySentinel);
            }

            if (RegisteredTypes.TryGetValue(typeName!, out var exact))
            {
                return exact;
            }

            if (CaseInsensitiveFallback.TryGetValue(typeName!, out var ci))
            {
                return ci;
            }

            var gameType = typeof(Utilities.GameManager).Assembly.GetType(typeName, throwOnError: false);
            if (gameType != null)
            {
                return gameType;
            }

            return Type.GetType(typeName, throwOnError: false);
        }

        /// <summary>
        /// Drop-in replacement for System.Activator.CreateInstance(Type) injected alongside ResolveType.
        /// </summary>
        public static object? CreateInstanceForType(Type? type)
        {
            if (type == typeof(CustomFactorySentinel))
            {
                var factory = _pendingFactory;
                _pendingFactory = null;
                if (factory == null)
                {
                    ModLog.Warn("ModTypeResolver: CustomFactorySentinel instantiated with no pending factory on current thread.");
                    return null;
                }
                return factory();
            }

            _pendingFactory = null;
            return type != null ? Activator.CreateInstance(type) : null;
        }

        public static int RegisteredAliasCount => RegisteredTypes.Count + RegisteredFactories.Count;
    }
}
