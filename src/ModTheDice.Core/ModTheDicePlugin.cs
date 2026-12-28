using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using BepInEx;
using GameData;
using HarmonyLib;
using ModTheDice.Config;
using ModTheDice.Debug;
using ModTheDice.Hooks;
using ModTheDice.Localization;
using ModTheDice.Logging;
using ModTheDice.Modding;
using ModTheDice.Patches;
using ModTheDice.Registries;
using ModTheDice.UI;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ModTheDice
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class ModTheDicePlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.modthedice.core";
        public const string PluginName = "ModTheDice Core";
        public const string PluginVersion = "0.2.2";

        public static ModTheDicePlugin Instance { get; private set; } = null!;
        public static LoaderConfig LoaderConfig { get; private set; } = null!;
        public static Harmony CoreHarmony { get; private set; } = null!;
        public static Dictionary<string, int> PatchCounts { get; } = new Dictionary<string, int>(StringComparer.Ordinal);

        private static readonly ConcurrentQueue<Action> MainThreadActions = new ConcurrentQueue<Action>();
        private static int _mainThreadId = -1;

        public static bool IsMainThread => _mainThreadId > 0 && Thread.CurrentThread.ManagedThreadId == _mainThreadId;

        /// <summary>
        /// Safely invokes an action on the Unity main thread. Runs immediately if already on the main thread.
        /// </summary>
        public static void RunOnMainThread(Action action)
        {
            if (action == null) return;
            if (IsMainThread)
            {
                action();
                return;
            }
            MainThreadActions.Enqueue(action);
        }

        internal static void DrainMainThreadActions()
        {
            int processed = 0;
            while (processed < 64 && MainThreadActions.TryDequeue(out var action))
            {
                try { action(); }
                catch (Exception ex) { ModLog.Error(ex, "Main-thread dispatched action threw"); }
                processed++;
            }
        }

        private void Awake()
        {
            Instance = this;
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            LoaderConfig = new LoaderConfig(Config);
            ModLog.Initialize(Logger, LoaderConfig.EnableVerboseLogging.Value);

            ModLog.Info($"=== {PluginName} v{PluginVersion} starting ===");

            try
            {
                // 1. Discover & initialize user mods BEFORE applying save-isolation & game data loads
                var gameRootDir = Paths.GameRootPath;
                if (string.IsNullOrWhiteSpace(gameRootDir))
                {
                    gameRootDir = Directory.GetParent(Application.dataPath)?.FullName ?? Environment.CurrentDirectory;
                }

                ModManager.Initialize(gameRootDir, LoaderConfig);

                // 2. Apply Core Harmony Patches (supports both class-level [HarmonyPatch] and method-level [HarmonyPatch])
                CoreHarmony = new Harmony(PluginGuid);
                ApplyCorePatches(CoreHarmony);

                // 3. Initialize Unity Localization bridge
                LocalizationManager.InitializeRuntimeHooks();

                // 4. Safety net: ensure late-loaded or already-awake managers receive injected mod content
                SceneManager.sceneLoaded += OnSceneLoaded;
                EnsureContentInjectedIfManagersExist();

                // 5. Attach persistent in-game Mods UI, Console & local Debug Bridge
                var host = new GameObject("ModTheDice_Host");
                DontDestroyOnLoad(host);
                host.hideFlags = HideFlags.HideAndDontSave;
                host.AddComponent<MainThreadDispatcher>();
                host.AddComponent<ModOverlayUI>();

                if (LoaderConfig.EnableDebugBridge.Value)
                {
                    host.AddComponent<DebugBridgeServer>();
                }

                var totalPatches = PatchCounts.Values.Sum();
                ModLog.Info($"=== {PluginName} ready ({ModManager.GetLoadedMods().Count} mod(s), {totalPatches} core patch(es)). Press {LoaderConfig.ModsMenuHotkey.Value} (Mods) / {LoaderConfig.ConsoleHotkey.Value} (Console) ===");
            }
            catch (Exception ex)
            {
                ModLog.Error(ex, "Fatal error while initializing ModTheDice.Core");
            }
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            ModLog.Debug($"Scene loaded: {scene.name} ({mode})");
            EnsureContentInjectedIfManagersExist();
            if (string.Equals(scene.name, "Main Menu", StringComparison.OrdinalIgnoreCase))
            {
                ModTheDice.Models.CustomRelicProxy.CleanupAllSubscriptions();
            }
        }

        internal static void EnsureContentInjectedIfManagersExist()
        {
            if (CardDataManager.Instance != null)
            {
                ContentRegistry.Instance.InjectAllCards(CardDataManager.Instance);
            }

            if (DataManager.Instance != null)
            {
                var relicMgr = DataManager.Instance.GetRelicDataManager();
                if (relicMgr != null) ContentRegistry.Instance.InjectAllRelics(relicMgr);

                var abMgr = DataManager.Instance.GetAbilityDataManager();
                if (abMgr != null) ContentRegistry.Instance.InjectAllAbilities(abMgr);

                ContentRegistry.Instance.InjectAssetsAndEnemies(DataManager.Instance);
            }
        }

        private static void ApplyCorePatches(Harmony harmony)
        {
            SafePatch(harmony, typeof(ReflectionFactoryPatches), "ReflectionFactoryPatches");
            SafePatch(harmony, typeof(KeywordPatches), "KeywordPatches");
            SafePatch(harmony, typeof(DataInjectionPatches), "DataInjectionPatches");
            SafePatch(harmony, typeof(LocalizationPatches), "LocalizationPatches");
            SafePatch(harmony, typeof(SaveIsolationPatches), "SaveIsolationPatches");
            SafePatch(harmony, typeof(AchievementPatches), "AchievementPatches");
            SafePatch(harmony, typeof(GameHooksPatch), "GameHooksPatch");
        }

        private static void SafePatch(Harmony harmony, Type patchClass, string label)
        {
            try
            {
                int beforeCount = harmony.GetPatchedMethods().Count();
                bool hasClassAttribute = patchClass.GetCustomAttributes(typeof(HarmonyPatch), inherit: false).Length > 0;

                if (hasClassAttribute)
                {
                    harmony.CreateClassProcessor(patchClass).Patch();
                }
                else
                {
                    // Method-level [HarmonyPatch(...)] declarations require PatchAll(Type) or per-method Patch
                    harmony.PatchAll(patchClass);
                }

                int afterCount = harmony.GetPatchedMethods().Count();
                int added = afterCount - beforeCount;
                PatchCounts[label] = added;

                if (added <= 0)
                {
                    ModLog.Warn($"Patch group '{label}' applied 0 new methods! Verify target signatures.");
                }
                else
                {
                    ModLog.Info($"Applied {label} ({added} method(s) patched).");
                }
            }
            catch (Exception ex)
            {
                PatchCounts[label] = -1;
                ModLog.Error(ex, $"Failed to apply {label}");
            }
        }
    }

    internal sealed class MainThreadDispatcher : MonoBehaviour
    {
        private void Update()
        {
            ModTheDicePlugin.DrainMainThreadActions();
        }
    }
}
