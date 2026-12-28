using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using ModTheDice.Logging;
using Newtonsoft.Json;

namespace ModTheDice.Config
{
    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
    public class ConfigOptionAttribute : Attribute
    {
        public string Label { get; }
        public string Description { get; set; } = "";
        public int Order { get; set; } = 0;

        public ConfigOptionAttribute(string label)
        {
            Label = label;
        }
    }

    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
    public sealed class ConfigToggleAttribute : ConfigOptionAttribute
    {
        public ConfigToggleAttribute(string label) : base(label) { }
    }

    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
    public sealed class ConfigSliderAttribute : ConfigOptionAttribute
    {
        public float Min { get; }
        public float Max { get; }

        public ConfigSliderAttribute(string label, float min, float max) : base(label)
        {
            Min = min;
            Max = max;
        }
    }

    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
    public sealed class ConfigIntAttribute : ConfigOptionAttribute
    {
        public int Min { get; }
        public int Max { get; }

        public ConfigIntAttribute(string label, int min = int.MinValue, int max = int.MaxValue) : base(label)
        {
            Min = min;
            Max = max;
        }
    }

    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
    public sealed class ConfigTextAttribute : ConfigOptionAttribute
    {
        public ConfigTextAttribute(string label) : base(label) { }
    }

    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
    public sealed class ConfigDropdownAttribute : ConfigOptionAttribute
    {
        public string[] Options { get; }

        public ConfigDropdownAttribute(string label, params string[] options) : base(label)
        {
            Options = options ?? Array.Empty<string>();
        }
    }

    /// <summary>
    /// Declarative per-mod configuration base class mirroring Slay the Spire 2 BaseLib's ModConfig.
    /// Automatically persists to JSON and renders an interactive settings window inside the F8 Mods panel.
    /// </summary>
    public abstract class ModConfig
    {
        [JsonIgnore] public string ModId { get; internal set; } = "";
        [JsonIgnore] public string ConfigFilePath { get; internal set; } = "";

        public event Action? OnChanged;

        public virtual void OnConfigChanged() { }

        public void NotifyChanged()
        {
            try
            {
                OnConfigChanged();
                OnChanged?.Invoke();
            }
            catch (Exception ex)
            {
                ModLog.Error(ex, $"ModConfig.OnConfigChanged failed for '{ModId}'", ModId);
            }
        }

        public void Save()
        {
            if (string.IsNullOrWhiteSpace(ConfigFilePath)) return;
            try
            {
                var dir = Path.GetDirectoryName(ConfigFilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir!);
                File.WriteAllText(ConfigFilePath, JsonConvert.SerializeObject(this, Formatting.Indented));
            }
            catch (Exception ex)
            {
                ModLog.Error(ex, $"Failed to save ModConfig to '{ConfigFilePath}'", ModId);
            }
        }

        public void Load()
        {
            TryLoad();
        }

        internal bool TryLoad()
        {
            if (string.IsNullOrWhiteSpace(ConfigFilePath) || !File.Exists(ConfigFilePath)) return false;
            try
            {
                JsonConvert.PopulateObject(File.ReadAllText(ConfigFilePath), this);
                return true;
            }
            catch (Exception ex)
            {
                ModLog.Error(ex, $"Failed to parse ModConfig '{ConfigFilePath}'. Preserving existing file on disk and using defaults in memory.", ModId);
                return false;
            }
        }

        public void ResetToDefaults()
        {
            try
            {
                var fresh = (ModConfig)Activator.CreateInstance(GetType());
                foreach (var prop in GetConfigProperties())
                {
                    if (prop.CanRead && prop.CanWrite)
                    {
                        prop.SetValue(this, prop.GetValue(fresh));
                    }
                }
                Save();
                NotifyChanged();
            }
            catch (Exception ex)
            {
                ModLog.Error(ex, $"Failed to reset ModConfig for '{ModId}'", ModId);
            }
        }

        public PropertyInfo[] GetConfigProperties()
        {
            return GetType()
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.CanWrite && p.GetCustomAttribute<ConfigOptionAttribute>() != null)
                .OrderBy(p => p.GetCustomAttribute<ConfigOptionAttribute>()!.Order)
                .ThenBy(p => p.Name, StringComparer.Ordinal)
                .ToArray();
        }
    }

    public static class ModConfigRegistry
    {
        private static readonly Dictionary<string, ModConfig> ConfigsByModId =
            new Dictionary<string, ModConfig>(StringComparer.OrdinalIgnoreCase);

        public static T Register<T>(string modId) where T : ModConfig, new()
        {
            var cfg = new T();
            Register(modId, cfg);
            return cfg;
        }

        public static void Register(string modId, ModConfig config)
        {
            var configRoot = Path.Combine(Paths.ConfigPath ?? ".", "ModTheDice");
            config.ModId = modId;
            config.ConfigFilePath = Path.Combine(configRoot, $"{modId}.json");
            if (!File.Exists(config.ConfigFilePath))
            {
                config.Save();
            }
            else if (config.TryLoad())
            {
                // Persist any newly added default properties only if existing user JSON parsed cleanly
                config.Save();
            }
            ConfigsByModId[modId] = config;
            ModLog.Debug($"Registered ModConfig ({config.GetType().Name}) -> {config.ConfigFilePath}", modId);
        }

        public static bool TryGet(string modId, out ModConfig config)
            => ConfigsByModId.TryGetValue(modId, out config);

        public static T? Get<T>(string modId) where T : ModConfig
            => ConfigsByModId.TryGetValue(modId, out var cfg) ? cfg as T : null;

        public static IReadOnlyDictionary<string, ModConfig> All => ConfigsByModId;
    }
}
