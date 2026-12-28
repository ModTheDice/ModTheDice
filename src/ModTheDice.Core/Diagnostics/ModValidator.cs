using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ModTheDice.Localization;
using ModTheDice.Models;
using ModTheDice.Modding;
using ModTheDice.Registries;

namespace ModTheDice.Diagnostics
{
    public sealed class ValidationIssue
    {
        public string Severity { get; } // ERROR or WARN
        public string ModId { get; }
        public string Category { get; }
        public string Message { get; }

        public ValidationIssue(string severity, string modId, string category, string message)
        {
            Severity = severity;
            ModId = modId;
            Category = category;
            Message = message;
        }

        public override string ToString() => $"[{Severity}][{ModId}][{Category}] {Message}";
    }

    /// <summary>
    /// Static/startup diagnostic validator mirroring Alchyr.Sts2.ModAnalyzers:
    /// detects missing localization keys, SmartFormat {Number}/{Number1} placeholder mismatches,
    /// unregistered effect/relic factories, and invalid number indexing (e.g. {Number0}).
    /// </summary>
    public static class ModValidator
    {
        private static readonly Regex PlaceholderRegex = new Regex(@"\{([A-Za-z0-9_]+)\}", RegexOptions.Compiled);

        public static List<ValidationIssue> ValidateAll()
        {
            var issues = new List<ValidationIssue>();

            // 1. Validate registered cards (avoid leaking temporary ScriptableObjects)
            foreach (var entry in ContentRegistry.Instance.RegisteredCards)
            {
                bool tempCreated = false;
                var so = entry.PrebuiltSo;
                if (so == null && entry.Builder != null)
                {
                    so = entry.Builder.BuildCardSo();
                    tempCreated = so != null;
                }
                if (so == null) continue;

                try
                {
                    var cardName = so.cardName;
                    var modId = entry.SourceModId;

                    if (!LocalizationManager.HasEntryAnyLocale("CardName", cardName))
                    {
                        issues.Add(new ValidationIssue("WARN", modId, "Localization",
                            $"Card '{cardName}' is missing entry in 'CardName.json'."));
                    }

                    var effects = so.CardInfo.cardEffectInfos;
                    if (effects != null)
                    {
                        foreach (var ce in effects)
                        {
                            var eff = ce.effectInfo;
                            if (eff == null) continue;

                            if (string.Equals(eff.effectName, "SpecialEffect", StringComparison.OrdinalIgnoreCase) &&
                                !string.IsNullOrEmpty(eff.specialEffectString))
                            {
                                if (!ModTypeResolver.HasResolution(eff.specialEffectString))
                                {
                                    issues.Add(new ValidationIssue("ERROR", modId, "Factory",
                                        $"Card '{cardName}' references SpecialEffect '{eff.specialEffectString}', which is not registered in ModTypeResolver."));
                                }

                                var desKey = eff.specialEffectString.StartsWith("MTDCard_", StringComparison.Ordinal)
                                    ? eff.specialEffectString.Substring("MTDCard_".Length)
                                    : eff.specialEffectString;

                                ValidateEffectDescription(issues, modId, cardName, desKey, eff.effectNumberInfos?.Count ?? 0);
                            }
                        }
                    }
                }
                finally
                {
                    if (tempCreated && so != null)
                    {
                        UnityEngine.Object.DestroyImmediate(so);
                    }
                }
            }

            // 2. Validate registered relics (avoid leaking temporary ScriptableObjects)
            foreach (var entry in ContentRegistry.Instance.RegisteredRelics)
            {
                bool tempCreated = false;
                var so = entry.PrebuiltSo;
                if (so == null && entry.Builder != null)
                {
                    so = entry.Builder.BuildRelicSo();
                    tempCreated = so != null;
                }
                if (so?.relicInfo == null)
                {
                    if (tempCreated && so != null) UnityEngine.Object.DestroyImmediate(so);
                    continue;
                }

                try
                {
                    var rName = so.relicInfo.relicName;
                    var modId = entry.SourceModId;

                    if (!LocalizationManager.HasEntryAnyLocale("Relic", rName))
                    {
                        issues.Add(new ValidationIssue("WARN", modId, "Localization",
                            $"Relic '{rName}' is missing name entry in 'Relic.json'."));
                    }

                    if (so.relicInfo.useSpecialDesKey && !LocalizationManager.HasEntryAnyLocale("Relic", rName + "_Des"))
                    {
                        issues.Add(new ValidationIssue("WARN", modId, "Localization",
                            $"Relic '{rName}' has useSpecialDesKey=true but is missing '{rName}_Des' in 'Relic.json'."));
                    }

                    if (so.relicInfo.isSpecialRelic && !ModTypeResolver.HasResolution(rName))
                    {
                        issues.Add(new ValidationIssue("ERROR", modId, "Factory",
                            $"Relic '{rName}' has isSpecialRelic=true but no RelicBase/CustomRelic factory is registered."));
                    }
                }
                finally
                {
                    if (tempCreated && so != null)
                    {
                        UnityEngine.Object.DestroyImmediate(so);
                    }
                }
            }

            // 3. Validate custom keywords
            foreach (var kw in KeywordRegistry.All)
            {
                if (!LocalizationManager.HasEntryAnyLocale("KeyWord", kw.KeywordId))
                {
                    issues.Add(new ValidationIssue("WARN", kw.SourceModId, "Localization",
                        $"Keyword '{kw.KeywordId}' is missing entry in 'KeyWord.json'."));
                }
            }

            return issues;
        }

        private static void ValidateEffectDescription(List<ValidationIssue> issues, string modId, string cardName, string desKey, int expectedNumberCount)
        {
            var localeTexts = LocalizationManager.GetAllLocaleTexts("EffectDescription", desKey);
            if (localeTexts.Count == 0)
            {
                issues.Add(new ValidationIssue("WARN", modId, "Localization",
                    $"Card '{cardName}' effect description key '{desKey}' is missing in 'EffectDescription.json'."));
                return;
            }

            foreach (var (locale, text) in localeTexts)
            {
                if (string.IsNullOrEmpty(text)) continue;

                if (text.Contains("{Number0}"))
                {
                    issues.Add(new ValidationIssue("ERROR", modId, "SmartFormat",
                        $"EffectDescription['{desKey}'] ({locale}) uses '{{Number0}}', which fails SmartFormat in DICEOMANCER! Use '{{Number}}' for index 0 and '{{Number1}}' for index 1."));
                }

                if (expectedNumberCount > 0)
                {
                    var matches = PlaceholderRegex.Matches(text)
                        .Cast<Match>()
                        .Select(m => m.Groups[1].Value)
                        .Where(k => k.StartsWith("Number", StringComparison.Ordinal))
                        .Distinct()
                        .ToList();

                    if (matches.Count != expectedNumberCount)
                    {
                        issues.Add(new ValidationIssue("WARN", modId, "SmartFormat",
                            $"EffectDescription['{desKey}'] ({locale}) has {matches.Count} Number placeholder(s) ({string.Join(", ", matches)}), but card defines {expectedNumberCount} RNumber(s)."));
                    }
                }
            }
        }
    }
}
