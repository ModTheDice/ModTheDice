using System;
using System.Collections.Generic;
using System.IO;
using ModTheDice.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ModTheDice.Save
{
    /// <summary>
    /// Sidecar JSON campaign save store (analogous to Slay the Spire BaseMod CustomSavable)
    /// so mods can persist arbitrary run data without colliding with CampaignSave.xml's DataContractSerializer.
    /// </summary>
    public sealed class ModSaveStore
    {
        public static ModSaveStore Instance { get; } = new ModSaveStore();

        private Dictionary<string, JToken> _campaignValues = new Dictionary<string, JToken>(StringComparer.OrdinalIgnoreCase);

        public void Set<T>(string modId, string key, T value)
        {
            var fullKey = $"{modId}:{key}";
            _campaignValues[fullKey] = value == null ? JValue.CreateNull() : JToken.FromObject(value);
        }

        public T Get<T>(string modId, string key, T defaultValue = default!)
        {
            var fullKey = $"{modId}:{key}";
            if (_campaignValues.TryGetValue(fullKey, out var token) && token != null && token.Type != JTokenType.Null)
            {
                try
                {
                    return token.ToObject<T>()!;
                }
                catch (Exception ex)
                {
                    ModLog.Error(ex, $"Failed deserializing ModSaveStore key '{fullKey}'");
                }
            }
            return defaultValue;
        }

        public bool Remove(string modId, string key) => _campaignValues.Remove($"{modId}:{key}");
        public void Clear() => _campaignValues.Clear();

        internal void SaveToFolder(string saveFolder)
        {
            if (string.IsNullOrWhiteSpace(saveFolder)) return;
            try
            {
                Directory.CreateDirectory(saveFolder);
                var path = Path.Combine(saveFolder, "ModCampaignData.json");
                File.WriteAllText(path, JsonConvert.SerializeObject(_campaignValues, Formatting.Indented));
            }
            catch (Exception ex)
            {
                ModLog.Error(ex, "Failed saving ModCampaignData.json");
            }
        }

        internal void LoadFromFolder(string saveFolder)
        {
            _campaignValues.Clear();
            if (string.IsNullOrWhiteSpace(saveFolder)) return;
            try
            {
                var path = Path.Combine(saveFolder, "ModCampaignData.json");
                if (!File.Exists(path)) return;
                var loaded = JsonConvert.DeserializeObject<Dictionary<string, JToken>>(File.ReadAllText(path));
                if (loaded != null)
                {
                    // Copy into existing OrdinalIgnoreCase dictionary so case-insensitivity is preserved after load
                    foreach (var kv in loaded)
                    {
                        _campaignValues[kv.Key] = kv.Value;
                    }
                }
            }
            catch (Exception ex)
            {
                ModLog.Error(ex, "Failed loading ModCampaignData.json");
            }
        }

        internal void DeleteFromFolder(string saveFolder)
        {
            if (string.IsNullOrWhiteSpace(saveFolder)) return;
            try
            {
                var path = Path.Combine(saveFolder, "ModCampaignData.json");
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex)
            {
                ModLog.Error(ex, "Failed deleting ModCampaignData.json");
            }
        }
    }
}
