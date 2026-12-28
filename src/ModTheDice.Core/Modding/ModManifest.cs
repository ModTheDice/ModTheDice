using System.Collections.Generic;
using Newtonsoft.Json;

namespace ModTheDice.Modding
{
    public sealed class ModDependency
    {
        [JsonProperty("id")]
        public string Id { get; set; } = "";

        [JsonProperty("version")]
        public string Version { get; set; } = "";

        [JsonProperty("min_version")]
        public string? MinVersion { get; set; }

        [JsonProperty("optional")]
        public bool Optional { get; set; } = false;

        [JsonIgnore]
        public string EffectiveMinVersion => !string.IsNullOrWhiteSpace(MinVersion) ? MinVersion!.Trim() : (Version ?? "").Trim();
    }

    /// <summary>
    /// mod_manifest.json schema mirroring Slay the Spire 2's ModManager manifest
    /// with Unity/DICEOMANCER extensions.
    /// </summary>
    public sealed class ModManifest
    {
        [JsonProperty("id")]
        public string Id { get; set; } = "";

        [JsonProperty("name")]
        public string Name { get; set; } = "";

        [JsonProperty("author")]
        public string Author { get; set; } = "Unknown";

        [JsonProperty("version")]
        public string Version { get; set; } = "1.0.0";

        [JsonProperty("description")]
        public string Description { get; set; } = "";

        [JsonProperty("game_version")]
        public string GameVersion { get; set; } = "";

        /// <summary>Whether to load &lt;id&gt;.dll (or entry_dll if specified).</summary>
        [JsonProperty("has_dll")]
        public bool HasDll { get; set; } = true;

        /// <summary>Optional custom DLL filename relative to mod folder; defaults to &lt;id&gt;.dll.</summary>
        [JsonProperty("entry_dll")]
        public string? EntryDll { get; set; }

        /// <summary>Additional managed dependency DLLs inside the mod folder.</summary>
        [JsonProperty("extra_dlls")]
        public List<string> ExtraDlls { get; set; } = new List<string>();

        /// <summary>Whether to load a Unity AssetBundle (&lt;id&gt;.bundle) from the mod folder (Unity analog of StS2 has_pck).</summary>
        [JsonProperty("has_bundle")]
        public bool HasBundle { get; set; } = false;

        /// <summary>
        /// If true, enabling this mod switches saves to /MODDED_FULLVERSAVE/ and applies achievement protection.
        /// Set false for pure UI / QoL / visual mods.
        /// </summary>
        [JsonProperty("affects_gameplay")]
        public bool AffectsGameplay { get; set; } = true;

        /// <summary>Dependencies supporting either plain string IDs or structured ModDependency objects.</summary>
        [JsonProperty("dependencies")]
        public List<object> RawDependencies { get; set; } = new List<object>();

        [JsonProperty("conflicts")]
        public List<string> Conflicts { get; set; } = new List<string>();

        [JsonIgnore]
        public List<ModDependency> Dependencies { get; } = new List<ModDependency>();

        public void Normalize()
        {
            if (string.IsNullOrWhiteSpace(Name))
            {
                Name = Id;
            }

            Dependencies.Clear();
            if (RawDependencies == null) return;

            foreach (var raw in RawDependencies)
            {
                if (raw is string s && !string.IsNullOrWhiteSpace(s))
                {
                    Dependencies.Add(new ModDependency { Id = s.Trim() });
                }
                else if (raw != null)
                {
                    var json = JsonConvert.SerializeObject(raw);
                    var dep = JsonConvert.DeserializeObject<ModDependency>(json);
                    if (dep != null && !string.IsNullOrWhiteSpace(dep.Id))
                    {
                        Dependencies.Add(dep);
                    }
                }
            }
        }
    }
}
