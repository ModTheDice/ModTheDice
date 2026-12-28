using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using ModTheDice.Logging;
using ModTheDice.Registries;
using ModTheDice.Save;
using UnityEngine;

namespace ModTheDice.Modding
{
    public enum ModLoadState
    {
        Discovered,
        Disabled,
        Loaded,
        Failed
    }

    public sealed class LoadedMod
    {
        public ModManifest Manifest { get; }
        public string DirectoryPath { get; }
        public ModLoadState State { get; internal set; } = ModLoadState.Discovered;
        public string? ErrorMessage { get; internal set; }
        public Assembly? Assembly { get; internal set; }
        public List<Assembly> ExtraAssemblies { get; } = new List<Assembly>();
        public AssetBundle? AssetBundle { get; internal set; }
        public Harmony? Harmony { get; internal set; }
        public IDiceMod? ModInstance { get; internal set; }
        public ModContext? Context { get; internal set; }

        public string Id => Manifest.Id;
        public string Name => Manifest.Name;
        public string Version => Manifest.Version;
        public bool IsLoaded => State == ModLoadState.Loaded;

        public LoadedMod(ModManifest manifest, string directoryPath)
        {
            Manifest = manifest;
            DirectoryPath = directoryPath;
        }

        public string GetAssetPath(string relativePath)
        {
            return Path.Combine(DirectoryPath, "assets", relativePath);
        }

        public string GetContentPath(string relativePath)
        {
            return Path.Combine(DirectoryPath, "content", relativePath);
        }

        public string GetLocalizationPath()
        {
            return Path.Combine(DirectoryPath, "localization");
        }
    }

    public sealed class ModContext
    {
        public LoadedMod Mod { get; }
        public string ModId => Mod.Id;
        public string DirectoryPath => Mod.DirectoryPath;
        public ScopedModLogger Log { get; }
        public Harmony Harmony { get; }
        public ContentRegistry Content => ContentRegistry.Instance;
        public ModSaveStore Save => ModSaveStore.Instance;

        public ModContext(LoadedMod mod, Harmony harmony)
        {
            Mod = mod;
            Harmony = harmony;
            Log = new ScopedModLogger(mod.Id);
        }

        public Sprite? LoadSprite(string relativeAssetPath, float pixelsPerUnit = 100f)
        {
            var fullPath = Path.Combine(DirectoryPath, "assets", relativeAssetPath);
            return AssetLoader.LoadSpriteFromFile(fullPath, pixelsPerUnit);
        }

        public T? LoadBundleAsset<T>(string assetName) where T : UnityEngine.Object
        {
            return Mod.AssetBundle != null ? Mod.AssetBundle.LoadAsset<T>(assetName) : null;
        }
    }

    /// <summary>
    /// Optional lifecycle interface for structured mods.
    /// Mods can choose either [ModInitializer] (StS2 concise style) or IDiceMod (structured lifecycle style).
    /// </summary>
    public interface IDiceMod
    {
        void OnInitialize(ModContext context);
        void OnRegisterContent(ContentRegistry registry) { }
        void OnPostInit() { }
    }
}
