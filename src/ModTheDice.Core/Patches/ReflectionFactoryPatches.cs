using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Ability;
using Combat;
using Combat.Enemy.EnemyIntention;
using HarmonyLib;
using Keyword;
using ModTheDice.Logging;
using ModTheDice.Registries;
using Relic;
using Relic.RelicEffects;
using Utilities;

namespace ModTheDice.Patches
{
    /// <summary>
    /// Transpiles all 7 internal System.Type.GetType(string) + Activator.CreateInstance(Type)
    /// reflection factories in Assembly-CSharp so both explicit Mod subclasses AND single-file
    /// CustomCard/CustomRelic proxy factories resolve seamlessly.
    /// </summary>
    [HarmonyPatch]
    internal static class ReflectionFactoryPatches
    {
        private static readonly MethodInfo OriginalGetType =
            AccessTools.Method(typeof(Type), nameof(Type.GetType), new[] { typeof(string) });

        private static readonly MethodInfo ReplacementResolveType =
            AccessTools.Method(typeof(ModTypeResolver), nameof(ModTypeResolver.ResolveType), new[] { typeof(string) });

        private static readonly MethodInfo OriginalCreateInstance =
            AccessTools.Method(typeof(Activator), nameof(Activator.CreateInstance), new[] { typeof(Type) });

        private static readonly MethodInfo ReplacementCreateInstance =
            AccessTools.Method(typeof(ModTypeResolver), nameof(ModTypeResolver.CreateInstanceForType), new[] { typeof(Type) });

        private static IEnumerable<MethodBase> TargetMethods()
        {
            var targets = new MethodBase?[]
            {
                AccessTools.Method(typeof(EffectUtils), nameof(EffectUtils.GenerateEffectFromEffectInfo)),
                AccessTools.Method(typeof(RelicManager), "GenerateRelicEffectFromRelicInfo"),
                AccessTools.Method(typeof(RelicBase), nameof(RelicBase.GetRelicInfo)),
                AccessTools.Method(typeof(CardKeyWordUtil), nameof(CardKeyWordUtil.GenerateKeywordFromKeywordInfo)),
                AccessTools.Method(typeof(EnemyIntentionUtil), nameof(EnemyIntentionUtil.GenerateIntention)),
                AccessTools.Method(typeof(Character), "GenSpecialState"),
                AccessTools.Method(typeof(AbilityUtil), nameof(AbilityUtil.GenerateAbility))
            };

            foreach (var m in targets)
            {
                if (m != null) yield return m;
                else ModLog.Warn("One of the 7 reflection factory target methods could not be located.");
            }
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            int replacedGetType = 0;
            int replacedCreate = 0;
            foreach (var instr in instructions)
            {
                if (instr.Calls(OriginalGetType))
                {
                    yield return new CodeInstruction(OpCodes.Call, ReplacementResolveType)
                    {
                        labels = instr.labels,
                        blocks = instr.blocks
                    };
                    replacedGetType++;
                }
                else if (instr.Calls(OriginalCreateInstance))
                {
                    yield return new CodeInstruction(OpCodes.Call, ReplacementCreateInstance)
                    {
                        labels = instr.labels,
                        blocks = instr.blocks
                    };
                    replacedCreate++;
                }
                else
                {
                    yield return instr;
                }
            }

            ModLog.Debug($"Patched {replacedGetType} Type.GetType + {replacedCreate} CreateInstance in {original.DeclaringType?.Name}.{original.Name}");
        }
    }
}
