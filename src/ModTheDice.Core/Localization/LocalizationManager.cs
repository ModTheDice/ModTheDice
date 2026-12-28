using System;
using System.Collections.Generic;
using System.IO;
using ModTheDice.Logging;
using ModTheDice.Modding;
using Newtonsoft.Json;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.Localization.Tables;

namespace ModTheDice.Localization
{
    /// <summary>
    /// Dynamically injects mod localization entries into DICEOMANCER's Unity Localization StringTables
    /// (CardName, EffectDescription, Relic, KeyWord, Ability, Story, UI, etc.) and re-applies on locale switch.
    /// </summary>
    public static class LocalizationManager
    {
        private static readonly Dictionary<string, Dictionary<string, Dictionary<string, string>>> EntriesByLocale =
            new Dictionary<string, Dictionary<string, Dictionary<string, string>>>(StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<int> InjectedTableInstanceIds = new HashSet<int>();
        private static bool _hookedLocaleChange;

        public static void RegisterEntry(string localeCode, string tableName, string key, string value)
        {
            if (string.IsNullOrWhiteSpace(localeCode) || string.IsNullOrWhiteSpace(tableName) || string.IsNullOrWhiteSpace(key))
                return;

            var normalized = NormalizeLocaleCode(localeCode);
            if (!EntriesByLocale.TryGetValue(normalized, out var tables))
            {
                tables = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                EntriesByLocale[normalized] = tables;
            }

            if (!tables.TryGetValue(tableName, out var entries))
            {
                entries = new Dictionary<string, string>(StringComparer.Ordinal);
                tables[tableName] = entries;
            }

            entries[key] = value;
            InjectedTableInstanceIds.Clear();
        }

        public static void LoadModLocalizations(LoadedMod mod)
        {
            var locRoot = mod.GetLocalizationPath();
            if (!Directory.Exists(locRoot)) return;

            int loadedFiles = 0;
            foreach (var localeDir in Directory.GetDirectories(locRoot))
            {
                var localeCode = Path.GetFileName(localeDir);
                foreach (var jsonFile in Directory.GetFiles(localeDir, "*.json", SearchOption.TopDirectoryOnly))
                {
                    var tableName = Path.GetFileNameWithoutExtension(jsonFile);
                    try
                    {
                        var dict = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(jsonFile));
                        if (dict == null) continue;
                        foreach (var kv in dict)
                        {
                            RegisterEntry(localeCode, tableName, kv.Key, kv.Value);
                        }
                        loadedFiles++;
                    }
                    catch (Exception ex)
                    {
                        ModLog.Error(ex, $"Failed to parse localization file '{jsonFile}'", mod.Id);
                    }
                }
            }

            if (loadedFiles > 0)
            {
                ModLog.Info($"Loaded {loadedFiles} localization table file(s).", mod.Id);
            }
        }

        public static void ReloadAllFromDisk()
        {
            EntriesByLocale.Clear();
            InjectedTableInstanceIds.Clear();

            foreach (var mod in ModManager.GetLoadedMods())
            {
                LoadModLocalizations(mod);
            }

            var currentLocale = LocalizationSettings.SelectedLocale;
            if (currentLocale != null)
            {
                ApplyAllTablesForLocale(currentLocale);
            }
            ModLog.Info("Reloaded all mod localization JSON files.");
        }

        internal static void InitializeRuntimeHooks()
        {
            if (_hookedLocaleChange) return;
            _hookedLocaleChange = true;
            try
            {
                LocalizationSettings.SelectedLocaleChanged += OnSelectedLocaleChanged;
            }
            catch (Exception ex)
            {
                ModLog.Warn($"Deferred SelectedLocaleChanged subscription: {ex.Message}");
            }
        }

        private static void OnSelectedLocaleChanged(Locale locale)
        {
            if (locale == null) return;
            InjectedTableInstanceIds.Clear();
            ApplyAllTablesForLocale(locale);
        }

        public static void ApplyAllTablesForLocale(Locale locale)
        {
            if (locale == null || LocalizationSettings.StringDatabase == null) return;
            foreach (var tableName in GetAllRegisteredTableNames())
            {
                try
                {
                    var table = LocalizationSettings.StringDatabase.GetTable(tableName, locale);
                    if (table != null)
                    {
                        InjectIntoStringTable(table, locale, force: true);
                    }
                }
                catch (Exception ex)
                {
                    ModLog.Debug($"Skipping table '{tableName}' for locale '{locale.Identifier.Code}': {ex.Message}");
                }
            }
        }

        internal static void EnsureTableInjected(StringTable table, Locale? locale = null)
        {
            if (table == null) return;
            int id = table.GetInstanceID();
            if (InjectedTableInstanceIds.Contains(id)) return;
            InjectIntoStringTable(table, locale, force: false);
        }

        internal static void InjectIntoStringTable(StringTable table, Locale? locale = null, bool force = false)
        {
            if (table == null) return;
            int id = table.GetInstanceID();
            if (!force && InjectedTableInstanceIds.Contains(id)) return;

            var tableName = table.TableCollectionName;
            if (string.IsNullOrWhiteSpace(tableName)) return;

            var code = NormalizeLocaleCode(locale?.Identifier.Code ?? table.LocaleIdentifier.Code ?? "en");

            int injected = 0;
            injected += ApplyLocaleTable(table, "en", tableName);
            if (!string.Equals(code, "en", StringComparison.OrdinalIgnoreCase))
            {
                injected += ApplyLocaleTable(table, code, tableName);
            }

            InjectedTableInstanceIds.Add(id);
            if (injected > 0)
            {
                ModLog.Debug($"Injected {injected} localization entry(s) into '{tableName}' ({code}).");
            }
        }

        public static bool HasEntryAnyLocale(string tableName, string key)
        {
            return TryGetAnyLocaleText(tableName, key, out _);
        }

        public static bool TryGetAnyLocaleText(string tableName, string key, out string text)
        {
            foreach (var tables in EntriesByLocale.Values)
            {
                if (tables.TryGetValue(tableName, out var entries) && entries.TryGetValue(key, out text!))
                {
                    return true;
                }
            }
            text = "";
            return false;
        }

        public static List<(string Locale, string Text)> GetAllLocaleTexts(string tableName, string key)
        {
            var results = new List<(string Locale, string Text)>();
            foreach (var kv in EntriesByLocale)
            {
                if (kv.Value.TryGetValue(tableName, out var entries) && entries.TryGetValue(key, out var text))
                {
                    results.Add((kv.Key, text));
                }
            }
            return results;
        }

        internal static bool TryResolveFallbackText(string tableName, string key, Locale? locale, out string value)
        {
            var code = NormalizeLocaleCode(locale?.Identifier.Code ?? LocalizationSettings.SelectedLocale?.Identifier.Code ?? "en");
            if (TryLookup(code, tableName, key, out value)) return true;
            if (!string.Equals(code, "en", StringComparison.OrdinalIgnoreCase) && TryLookup("en", tableName, key, out value)) return true;
            value = "";
            return false;
        }

        private static bool TryLookup(string localeCode, string tableName, string key, out string value)
        {
            if (EntriesByLocale.TryGetValue(localeCode, out var tables) &&
                tables.TryGetValue(tableName, out var entries) &&
                entries.TryGetValue(key, out value!))
            {
                return true;
            }
            value = "";
            return false;
        }

        private static int ApplyLocaleTable(StringTable table, string localeCode, string tableName)
        {
            if (!EntriesByLocale.TryGetValue(localeCode, out var tables)) return 0;
            if (!tables.TryGetValue(tableName, out var entries)) return 0;

            int count = 0;
            foreach (var kv in entries)
            {
                var entry = table.GetEntry(kv.Key) ?? table.AddEntry(kv.Key, kv.Value);
                entry.Value = kv.Value;
                if (kv.Value != null && kv.Value.IndexOf('{') >= 0 && kv.Value.IndexOf('}') >= 0)
                {
                    entry.IsSmart = true;
                }
                count++;
            }
            return count;
        }

        private static HashSet<string> GetAllRegisteredTableNames()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tables in EntriesByLocale.Values)
            {
                foreach (var name in tables.Keys) set.Add(name);
            }
            return set;
        }

        private static string NormalizeLocaleCode(string code)
        {
            var c = code.Trim().Replace('_', '-').ToLowerInvariant();
            if (c == "zh" || c == "zh-cn" || c == "zh-hans" || c == "chinese" || c == "zhs") return "zh-Hans";
            if (c == "zh-tw" || c == "zh-hk" || c == "zh-hant" || c == "zht") return "zh-Hant";
            if (c.StartsWith("en")) return "en";
            if (c.StartsWith("ja")) return "ja";
            if (c.StartsWith("ko")) return "ko";
            if (c.StartsWith("fr")) return "fr";
            if (c.StartsWith("de")) return "de";
            if (c.StartsWith("es")) return "es";
            if (c.StartsWith("ru")) return "ru";
            if (c.StartsWith("pt")) return "pt-BR";
            return code;
        }
    }
}
