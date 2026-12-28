using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using ModTheDice.Config;
using ModTheDice.Localization;
using ModTheDice.Logging;
using ModTheDice.Registries;
using Newtonsoft.Json;
using UnityEngine;

namespace ModTheDice.Modding
{
    /// <summary>
    /// Core mod discovery, dependency resolution, assembly loading, and lifecycle orchestration.
    /// Mirrors Slay the Spire 2's MegaCrit.Sts2.Core.Modding.ModManager.
    /// </summary>
    public static class ModManager
    {
        private static readonly List<LoadedMod> AllMods = new List<LoadedMod>();
        private static readonly Dictionary<string, LoadedMod> ModMap = new Dictionary<string, LoadedMod>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Assembly> LoadedAssembliesBySimpleName = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

        private static readonly object ConfigLock = new object();
        private static LoaderConfig? _config;
        private static bool _initialized;

        public static string ModsDirectory { get; private set; } = "";
        public static bool HasGameplayAffectingMods { get; private set; }

        public static IReadOnlyList<LoadedMod> GetAllMods() => AllMods;
        public static IReadOnlyList<LoadedMod> GetLoadedMods() => AllMods.Where(m => m.IsLoaded).ToList();

        public static bool IsModLoaded(string modId)
        {
            return ModMap.TryGetValue(modId, out var mod) && mod.IsLoaded;
        }

        public static LoadedMod? GetMod(string modId)
        {
            return ModMap.TryGetValue(modId, out var mod) ? mod : null;
        }

        internal static void Initialize(string gameRootDir, LoaderConfig config)
        {
            if (_initialized) return;
            _initialized = true;
            _config = config;

            ModsDirectory = Path.Combine(gameRootDir, "Mods");
            if (!Directory.Exists(ModsDirectory))
            {
                Directory.CreateDirectory(ModsDirectory);
                ModLog.Info($"Created Mods directory at: {ModsDirectory}");
            }

            // Apply any staged mod updates before discovering or loading any mod DLLs
            ModDownloader.ApplyPendingUpdates(ModsDirectory);

            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;

            DiscoverMods();
            var ordered = ResolveLoadOrder();

            // Compute affects_gameplay before SaveLoadManager initializes
            HasGameplayAffectingMods = ordered.Any(m => m.Manifest.AffectsGameplay);
            ModLog.Info($"Discovered {AllMods.Count} mod(s); loading {ordered.Count} active mod(s). AffectsGameplay={HasGameplayAffectingMods}");

            foreach (var mod in ordered)
            {
                LoadSingleMod(mod);
            }

            // Recompute in case any gameplay-affecting mod failed to load
            HasGameplayAffectingMods = AllMods.Any(m => m.IsLoaded && m.Manifest.AffectsGameplay);

            foreach (var mod in AllMods.Where(m => m.IsLoaded))
            {
                try
                {
                    mod.ModInstance?.OnPostInit();
                }
                catch (Exception ex)
                {
                    ModLog.Error(ex, "Error in OnPostInit", mod.Id);
                }
            }
        }

        public static bool IsModDisabledInConfig(string modId)
        {
            if (_config == null) return false;
            lock (ConfigLock)
            {
                var set = ParseDisabledSet(_config.DisabledModIds.Value);
                return set.Contains(modId);
            }
        }

        public static void SetModDisabledInConfig(string modId, bool disabled)
        {
            if (_config == null) return;
            lock (ConfigLock)
            {
                var set = ParseDisabledSet(_config.DisabledModIds.Value);
                if (disabled) set.Add(modId);
                else set.Remove(modId);
                _config.DisabledModIds.Value = string.Join(",", set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase));
            }
        }

        private static HashSet<string> ParseDisabledSet(string raw)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(raw)) return set;
            foreach (var item in raw.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = item.Trim();
                if (!string.IsNullOrEmpty(trimmed)) set.Add(trimmed);
            }
            return set;
        }

        private static void DiscoverMods()
        {
            AllMods.Clear();
            ModMap.Clear();

            var disabledSet = ParseDisabledSet(_config?.DisabledModIds.Value ?? "");

            // Sort directories deterministically so discovery order never depends on filesystem enumeration order
            foreach (var dir in Directory.GetDirectories(ModsDirectory).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var manifestPath = Path.Combine(dir, "mod_manifest.json");
                if (!File.Exists(manifestPath))
                {
                    manifestPath = Path.Combine(dir, "mod.json");
                    if (!File.Exists(manifestPath)) continue;
                }

                try
                {
                    var json = File.ReadAllText(manifestPath);
                    var manifest = JsonConvert.DeserializeObject<ModManifest>(json);
                    if (manifest == null || string.IsNullOrWhiteSpace(manifest.Id))
                    {
                        ModLog.Warn($"Skipping invalid manifest (missing 'id'): {manifestPath}");
                        continue;
                    }

                    manifest.Normalize();
                    if (!ModDownloader.IsSafeModId(manifest.Id))
                    {
                        ModLog.Error($"Skipping mod with unsafe id '{manifest.Id}' at '{manifestPath}'.");
                        continue;
                    }

                    if (ModMap.ContainsKey(manifest.Id))
                    {
                        ModLog.Warn($"Duplicate mod id '{manifest.Id}' found in '{dir}'; skipping duplicate.");
                        continue;
                    }

                    var mod = new LoadedMod(manifest, dir);
                    if (disabledSet.Contains(manifest.Id))
                    {
                        mod.State = ModLoadState.Disabled;
                        ModLog.Info($"Mod '{manifest.Id}' is disabled by user config.");
                    }

                    AllMods.Add(mod);
                    ModMap[manifest.Id] = mod;
                }
                catch (Exception ex)
                {
                    ModLog.Error(ex, $"Failed to parse manifest at {manifestPath}");
                }
            }
        }

        private static List<LoadedMod> ResolveLoadOrder()
        {
            var candidates = AllMods
                .Where(m => m.State == ModLoadState.Discovered)
                .OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var activeIds = new HashSet<string>(candidates.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);

            // 1. Symmetric, deterministic conflict check: if A conflicts with B (in either direction),
            // BOTH conflicting mods are flagged as Failed so outcome never depends on disk order.
            var conflictReasons = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in candidates)
            {
                foreach (var conflict in mod.Manifest.Conflicts ?? Enumerable.Empty<string>())
                {
                    if (string.IsNullOrWhiteSpace(conflict) ||
                        string.Equals(conflict, mod.Id, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (activeIds.Contains(conflict))
                    {
                        AddConflictReason(conflictReasons, mod.Id, conflict);
                        AddConflictReason(conflictReasons, conflict, mod.Id);
                    }
                }
            }

            if (conflictReasons.Count > 0)
            {
                foreach (var mod in candidates.ToList())
                {
                    if (conflictReasons.TryGetValue(mod.Id, out var others))
                    {
                        var list = string.Join(", ", others.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
                        mod.State = ModLoadState.Failed;
                        mod.ErrorMessage = $"Conflicts with enabled mod(s): {list}.";
                        ModLog.Error(mod.ErrorMessage, mod.Id);
                        candidates.Remove(mod);
                        activeIds.Remove(mod.Id);
                    }
                }
            }

            // 2. Validate hard dependencies & minimum version requirements iteratively
            bool changed;
            do
            {
                changed = false;
                foreach (var mod in candidates.ToList())
                {
                    foreach (var dep in mod.Manifest.Dependencies)
                    {
                        var minVer = dep.EffectiveMinVersion;
                        if (string.Equals(dep.Id, "ModTheDice.Core", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!string.IsNullOrEmpty(minVer) && !IsVersionSatisfied(ModTheDicePlugin.PluginVersion, minVer))
                            {
                                mod.State = ModLoadState.Failed;
                                mod.ErrorMessage = $"Requires ModTheDice.Core >= {minVer}, but running v{ModTheDicePlugin.PluginVersion}.";
                                ModLog.Error(mod.ErrorMessage, mod.Id);
                                candidates.Remove(mod);
                                activeIds.Remove(mod.Id);
                                changed = true;
                                break;
                            }
                            continue;
                        }

                        if (!activeIds.Contains(dep.Id))
                        {
                            if (dep.Optional) continue;

                            mod.State = ModLoadState.Failed;
                            mod.ErrorMessage = $"Missing required dependency '{dep.Id}'.";
                            ModLog.Error(mod.ErrorMessage, mod.Id);
                            candidates.Remove(mod);
                            activeIds.Remove(mod.Id);
                            changed = true;
                            break;
                        }

                        if (!string.IsNullOrEmpty(minVer) && ModMap.TryGetValue(dep.Id, out var depMod))
                        {
                            if (!IsVersionSatisfied(depMod.Version, minVer))
                            {
                                if (dep.Optional)
                                {
                                    ModLog.Warn($"Optional dependency '{dep.Id}' is v{depMod.Version} (< required {minVer}).", mod.Id);
                                    continue;
                                }

                                mod.State = ModLoadState.Failed;
                                mod.ErrorMessage = $"Dependency '{dep.Id}' requires >= {minVer}, found v{depMod.Version}.";
                                ModLog.Error(mod.ErrorMessage, mod.Id);
                                candidates.Remove(mod);
                                activeIds.Remove(mod.Id);
                                changed = true;
                                break;
                            }
                        }
                    }
                }
            } while (changed);

            // Kahn topological sort
            var inDegree = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var edges = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (var mod in candidates)
            {
                inDegree[mod.Id] = 0;
                edges[mod.Id] = new List<string>();
            }

            foreach (var mod in candidates)
            {
                foreach (var dep in mod.Manifest.Dependencies)
                {
                    if (!activeIds.Contains(dep.Id)) continue;
                    edges[dep.Id].Add(mod.Id);
                    inDegree[mod.Id]++;
                }
            }

            var queue = new Queue<string>(
                inDegree.Where(kv => kv.Value == 0)
                        .Select(kv => kv.Key)
                        .OrderBy(k => k, StringComparer.OrdinalIgnoreCase));

            var ordered = new List<LoadedMod>();
            while (queue.Count > 0)
            {
                var id = queue.Dequeue();
                ordered.Add(ModMap[id]);
                foreach (var next in edges[id])
                {
                    inDegree[next]--;
                    if (inDegree[next] == 0)
                    {
                        queue.Enqueue(next);
                    }
                }
            }

            if (ordered.Count < candidates.Count)
            {
                foreach (var mod in candidates.Where(m => !ordered.Contains(m)))
                {
                    mod.State = ModLoadState.Failed;
                    mod.ErrorMessage = "Circular dependency detected.";
                    ModLog.Error(mod.ErrorMessage, mod.Id);
                }
            }

            return ordered;
        }

        private static void LoadSingleMod(LoadedMod mod)
        {
            ModLog.Info($"Loading mod '{mod.Name}' ({mod.Id} v{mod.Version})...");

            try
            {
                var harmony = new Harmony($"modthedice.mod.{mod.Id}");
                mod.Harmony = harmony;
                mod.Context = new ModContext(mod, harmony);

                // 1. Load optional Unity AssetBundle (Unity analog of StS2 has_pck)
                if (mod.Manifest.HasBundle)
                {
                    var bundlePath = Path.Combine(mod.DirectoryPath, $"{mod.Id}.bundle");
                    if (File.Exists(bundlePath))
                    {
                        mod.AssetBundle = AssetBundle.LoadFromFile(bundlePath);
                        if (mod.AssetBundle == null)
                        {
                            ModLog.Warn($"Failed to load AssetBundle at {bundlePath}", mod.Id);
                        }
                        else
                        {
                            ModLog.Info($"Loaded AssetBundle '{mod.Id}.bundle'", mod.Id);
                        }
                    }
                    else
                    {
                        ModLog.Warn($"Manifest declared has_bundle=true, but '{bundlePath}' was not found.", mod.Id);
                    }
                }

                // 2. Load declared extra_dlls before main mod DLL (strictly confined inside mod directory)
                if (mod.Manifest.ExtraDlls != null)
                {
                    foreach (var extra in mod.Manifest.ExtraDlls)
                    {
                        if (string.IsNullOrWhiteSpace(extra)) continue;
                        var extraPath = ModDownloader.GetSafeChildPath(mod.DirectoryPath, extra);
                        if (!File.Exists(extraPath))
                        {
                            throw new FileNotFoundException($"Declared extra_dll not found: {extra}", extraPath);
                        }
                        var asm = LoadManagedAssembly(extraPath);
                        mod.ExtraAssemblies.Add(asm);
                    }
                }

                // 3. Load localization tables (localization/<locale>/<TableName>.json)
                LocalizationManager.LoadModLocalizations(mod);

                // 4. Load data-only JSON content packs (content/cards, relics, abilities)
                JsonContentLoader.LoadModContentFolder(mod);

                // 5. Load main C# assembly and invoke entry points
                if (mod.Manifest.HasDll)
                {
                    var dllFileName = string.IsNullOrWhiteSpace(mod.Manifest.EntryDll)
                        ? $"{mod.Id}.dll"
                        : mod.Manifest.EntryDll!;
                    var dllPath = ModDownloader.GetSafeChildPath(mod.DirectoryPath, dllFileName);

                    if (!File.Exists(dllPath))
                    {
                        // Fallback: if single DLL in folder, pick it; otherwise fail cleanly
                        var fallbackDlls = Directory.GetFiles(mod.DirectoryPath, "*.dll");
                        if (fallbackDlls.Length == 1)
                        {
                            dllPath = fallbackDlls[0];
                        }
                        else
                        {
                            throw new FileNotFoundException($"Mod DLL '{dllFileName}' not found in '{mod.DirectoryPath}'.", dllPath);
                        }
                    }

                    var assembly = LoadManagedAssembly(dllPath);
                    mod.Assembly = assembly;

                    // StS2 BaseLib style: auto-discover CustomCard / CustomRelic / CustomKeyword / ModConfig
                    ContentRegistry.Instance.AutoRegisterAssembly(assembly, mod);

                    bool invokedExplicitEntry = InvokeEntryPoints(mod, assembly);

                    // StS2-style fallback: automatically apply Harmony patches if no explicit initializer was found
                    if (!invokedExplicitEntry && (_config?.EnableAutoPatchAllFallback.Value ?? true))
                    {
                        ModLog.Info("No [ModInitializer] or IDiceMod found; applying Harmony.PatchAll(assembly) automatically.", mod.Id);
                        harmony.PatchAll(assembly);
                    }
                }

                mod.State = ModLoadState.Loaded;
                ModLog.Info($"Successfully loaded '{mod.Name}' v{mod.Version}.", mod.Id);
            }
            catch (Exception ex)
            {
                mod.State = ModLoadState.Failed;
                mod.ErrorMessage = ex.Message;
                ModLog.Error(ex, $"Failed to load mod '{mod.Id}'", mod.Id);
            }
        }

        private static bool InvokeEntryPoints(LoadedMod mod, Assembly assembly)
        {
            bool invoked = false;
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException rtle)
            {
                types = rtle.Types.Where(t => t != null).ToArray()!;
                foreach (var le in rtle.LoaderExceptions)
                {
                    if (le != null) ModLog.Warn($"LoaderException scanning {mod.Id}: {le.Message}", mod.Id);
                }
            }

            // A) StS2 style: [ModInitializer("MethodName")]
            foreach (var type in types)
            {
                var attr = type.GetCustomAttribute<ModInitializerAttribute>();
                if (attr == null) continue;

                var method = type.GetMethod(
                    attr.MethodName,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);

                if (method == null)
                {
                    throw new MissingMethodException(
                        $"Class '{type.FullName}' has [ModInitializer(\"{attr.MethodName}\")] but no matching static method was found.");
                }

                var parameters = method.GetParameters();
                if (parameters.Length == 0)
                {
                    method.Invoke(null, null);
                }
                else if (parameters.Length == 1 && parameters[0].ParameterType == typeof(ModContext))
                {
                    method.Invoke(null, new object[] { mod.Context! });
                }
                else
                {
                    throw new InvalidOperationException(
                        $"Initializer '{type.FullName}.{method.Name}' must take 0 parameters or 1 ModContext parameter.");
                }

                ModLog.Debug($"Invoked [ModInitializer] {type.FullName}.{method.Name}", mod.Id);
                invoked = true;
            }

            // B) Structured interface style: IDiceMod
            foreach (var type in types)
            {
                if (type.IsAbstract || type.IsInterface) continue;
                if (!typeof(IDiceMod).IsAssignableFrom(type)) continue;

                var instance = (IDiceMod)Activator.CreateInstance(type);
                mod.ModInstance = instance;
                instance.OnInitialize(mod.Context!);
                instance.OnRegisterContent(ContentRegistry.Instance);
                ModLog.Debug($"Initialized IDiceMod '{type.FullName}'", mod.Id);
                invoked = true;
                break;
            }

            return invoked;
        }

        private static void AddConflictReason(Dictionary<string, List<string>> map, string modId, string conflictsWith)
        {
            if (!map.TryGetValue(modId, out var list))
            {
                list = new List<string>();
                map[modId] = list;
            }
            list.Add(conflictsWith);
        }

        internal static bool IsVersionSatisfied(string actualVersion, string requiredMinVersion)
        {
            if (string.IsNullOrWhiteSpace(requiredMinVersion)) return true;
            if (!TryParseSemVer(actualVersion, out var actual) || !TryParseSemVer(requiredMinVersion, out var required))
            {
                // If non-numeric version format is used, fall back to ordinal comparison equality or warn
                return string.Equals(actualVersion?.Trim(), requiredMinVersion.Trim(), StringComparison.OrdinalIgnoreCase);
            }
            return actual >= required;
        }

        private static bool TryParseSemVer(string? raw, out Version parsed)
        {
            parsed = new Version(0, 0, 0, 0);
            if (string.IsNullOrWhiteSpace(raw)) return false;

            var s = raw!.Trim();
            while (s.Length > 0 && (s[0] == 'v' || s[0] == 'V' || s[0] == '>' || s[0] == '=' || s[0] == '^' || s[0] == '~'))
            {
                s = s.Substring(1).TrimStart();
            }

            // Strip pre-release or build metadata suffix (-beta.1, +meta)
            int cut = s.IndexOfAny(new[] { '-', '+' });
            if (cut >= 0) s = s.Substring(0, cut);

            var parts = s.Split('.');
            if (parts.Length == 0 || parts.Length > 4) return false;
            var nums = new int[4];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i], out nums[i]) || nums[i] < 0) return false;
            }

            parsed = new Version(nums[0], nums[1], nums[2], nums[3]);
            return true;
        }

        private static Assembly LoadManagedAssembly(string path)
        {
            var asm = Assembly.LoadFrom(path);
            var simpleName = asm.GetName().Name;
            if (!string.IsNullOrEmpty(simpleName))
            {
                LoadedAssembliesBySimpleName[simpleName] = asm;
            }
            return asm;
        }

        private static Assembly? OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            var name = new AssemblyName(args.Name).Name;
            if (string.IsNullOrEmpty(name)) return null;

            if (LoadedAssembliesBySimpleName.TryGetValue(name, out var cached))
            {
                return cached;
            }

            foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (string.Equals(loaded.GetName().Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return loaded;
                }
            }

            return null;
        }
    }
}
