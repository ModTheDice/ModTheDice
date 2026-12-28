using System;
using System.Collections.Generic;
using System.Reflection;
using ModTheDice.Config;
using ModTheDice.Diagnostics;
using ModTheDice.Localization;
using ModTheDice.Logging;
using ModTheDice.Modding;
using ModTheDice.Patches;
using ModTheDice.Registries;
using UnityEngine;

namespace ModTheDice.UI
{
    /// <summary>
    /// Zero-dependency IMGUI overlay providing:
    /// - F8: In-game Mods Manager
    /// - F9: Developer Console (shared with MCP Debug Bridge)
    /// </summary>
    public sealed class ModOverlayUI : MonoBehaviour
    {
        private bool _showModsWindow;
        private bool _showConsoleWindow;
        private ModConfig? _activeConfig;
        private Rect _modsRect = new Rect(30, 30, 660, 500);
        private Rect _consoleRect = new Rect(80, 80, 760, 480);
        private Rect _configRect = new Rect(710, 30, 440, 460);
        private Vector2 _modsScroll;
        private Vector2 _consoleScroll;
        private Vector2 _configScroll;
        private string _consoleInput = "";
        private readonly List<string> _consoleOutput = new List<string>();
        private readonly Dictionary<string, string> _intDrafts = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// Set to true by an external console extension mod (such as ModernConsole) to take over the F9 console UI.
        /// </summary>
        public static bool ExternalConsoleActive { get; set; }

        /// <summary>
        /// Optional callback invoked when the user clicks "Open Console" inside the F8 Mods Manager.
        /// </summary>
        public static Action? OnOpenConsoleRequested { get; set; }

        /// <summary>
        /// Set to true by an external Mod Menu mod (such as ModMenu) to take over the F8 Mods Manager & Config UI.
        /// </summary>
        public static bool ExternalModsMenuActive { get; set; }

        /// <summary>
        /// Optional callback invoked to open the external Mod Menu UI.
        /// </summary>
        public static Action? OnOpenModsMenuRequested { get; set; }

        public static void RegisterConsoleCommand(string commandName, Action<string[]> handler)
            => ConsoleCommands.RegisterCommand(commandName, handler);

        private void Start()
        {
            ConsoleCommands.OnAsyncOutput += PrintConsole;
            PrintConsole("ModTheDice Console ready. Type 'help' or 'status' for available commands.");
        }

        private void OnDestroy()
        {
            ConsoleCommands.OnAsyncOutput -= PrintConsole;
        }

        private void Update()
        {
            if (!ExternalModsMenuActive && Input.GetKeyDown(ModTheDicePlugin.LoaderConfig.ModsMenuHotkey.Value))
            {
                _showModsWindow = !_showModsWindow;
            }

            if (!ExternalConsoleActive && Input.GetKeyDown(ModTheDicePlugin.LoaderConfig.ConsoleHotkey.Value))
            {
                _showConsoleWindow = !_showConsoleWindow;
            }
        }

        private void OnGUI()
        {
            if (ModManager.GetLoadedMods().Count > 0)
            {
                var badge = SaveIsolationPatches.IsSaveIsolated
                    ? $"ModTheDice v{ModTheDicePlugin.PluginVersion} | {ModManager.GetLoadedMods().Count} Mod(s) | MODDED SAVE | [{ModTheDicePlugin.LoaderConfig.ModsMenuHotkey.Value}] Mods [{ModTheDicePlugin.LoaderConfig.ConsoleHotkey.Value}] Console"
                    : $"ModTheDice v{ModTheDicePlugin.PluginVersion} | {ModManager.GetLoadedMods().Count} Mod(s) (QoL) | [{ModTheDicePlugin.LoaderConfig.ModsMenuHotkey.Value}] Mods";

                GUI.color = new Color(1f, 1f, 1f, 0.72f);
                GUI.Label(new Rect(12, Screen.height - 24, 800, 22), badge);
                GUI.color = Color.white;
            }

            if (!ExternalModsMenuActive && _showModsWindow)
            {
                _modsRect = GUI.Window(94821, _modsRect, DrawModsWindow, $"ModTheDice - Mods Manager ({ModManager.GetLoadedMods().Count}/{ModManager.GetAllMods().Count} Loaded)");
            }

            if (!ExternalConsoleActive && _showConsoleWindow)
            {
                _consoleRect = GUI.Window(94822, _consoleRect, DrawConsoleWindow, "ModTheDice - Developer Console");
            }

            if (!ExternalModsMenuActive && _activeConfig != null)
            {
                _configRect = GUI.Window(94823, _configRect, DrawConfigWindow, $"Mod Config - {_activeConfig.ModId}");
            }
        }

        private void DrawModsWindow(int id)
        {
            GUILayout.BeginVertical();

            GUILayout.Label($"Mods Directory: {ModManager.ModsDirectory}");
            GUILayout.Label($"Save Profile  : {(SaveIsolationPatches.IsSaveIsolated ? "MODDED (/MODDED_FULLVERSAVE/)" : "VANILLA")}   |   Custom Types: {ModTypeResolver.RegisteredAliasCount}   |   Cards: {ContentRegistry.Instance.RegisteredCards.Count}   |   Relics: {ContentRegistry.Instance.RegisteredRelics.Count}");
            GUILayout.Space(6);

            _modsScroll = GUILayout.BeginScrollView(_modsScroll, GUILayout.ExpandHeight(true));
            var allMods = ModManager.GetAllMods();
            if (allMods.Count == 0)
            {
                GUILayout.Label("No mods found in Mods/. Drop a mod folder containing mod_manifest.json into Mods/ and restart.");
            }
            else
            {
                foreach (var mod in allMods)
                {
                    GUILayout.BeginVertical("box");
                    GUILayout.BeginHorizontal();

                    bool currentlyDisabled = ModManager.IsModDisabledInConfig(mod.Id);
                    bool enabled = GUILayout.Toggle(!currentlyDisabled, "", GUILayout.Width(20));
                    if (enabled == currentlyDisabled)
                    {
                        ModManager.SetModDisabledInConfig(mod.Id, !enabled);
                        ModLog.Info($"Toggled mod '{mod.Id}' -> {(enabled ? "Enabled" : "Disabled")} (restart game to apply).");
                    }

                    var statusTag = mod.State switch
                    {
                        ModLoadState.Loaded => "[LOADED]",
                        ModLoadState.Disabled => "[DISABLED]",
                        ModLoadState.Failed => "[FAILED]",
                        _ => "[PENDING]"
                    };

                    var gameplayTag = mod.Manifest.AffectsGameplay ? "[Gameplay]" : "[QoL]";
                    GUILayout.Label($"{statusTag} {mod.Name} v{mod.Version}  ({mod.Id})  by {mod.Manifest.Author}  {gameplayTag}");
                    if (ModConfigRegistry.TryGet(mod.Id, out var modCfg))
                    {
                        if (GUILayout.Button("Config", GUILayout.Width(64)))
                        {
                            _intDrafts.Clear();
                            _activeConfig = (_activeConfig == modCfg) ? null : modCfg;
                        }
                    }
                    GUILayout.EndHorizontal();

                    if (!string.IsNullOrWhiteSpace(mod.Manifest.Description))
                    {
                        GUILayout.Label($"  {mod.Manifest.Description}");
                    }

                    if (!string.IsNullOrWhiteSpace(mod.ErrorMessage))
                    {
                        GUI.color = new Color(1f, 0.45f, 0.45f);
                        GUILayout.Label($"  Error: {mod.ErrorMessage}");
                        GUI.color = Color.white;
                    }

                    GUILayout.EndVertical();
                }
            }
            GUILayout.EndScrollView();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Validate Mods", GUILayout.Height(26)))
            {
                if (ExternalConsoleActive && OnOpenConsoleRequested != null)
                {
                    OnOpenConsoleRequested();
                }
                else
                {
                    _showConsoleWindow = true;
                }
                PrintConsole("> validate_mods");
                foreach (var line in ConsoleCommands.Execute("validate_mods")) PrintConsole(line);
            }
            if (GUILayout.Button("Reload Localizations", GUILayout.Height(26)))
            {
                LocalizationManager.ReloadAllFromDisk();
            }
            if (GUILayout.Button("Open Console", GUILayout.Height(26)))
            {
                if (ExternalConsoleActive && OnOpenConsoleRequested != null) OnOpenConsoleRequested();
                else _showConsoleWindow = true;
            }
            if (GUILayout.Button("Close (F8)", GUILayout.Height(26)))
            {
                _showModsWindow = false;
            }
            GUILayout.EndHorizontal();

            GUILayout.EndVertical();
            GUI.DragWindow(new Rect(0, 0, 10000, 22));
        }

        private void DrawConfigWindow(int id)
        {
            var cfg = _activeConfig;
            if (cfg == null) return;

            GUILayout.BeginVertical();
            GUILayout.Label($"File: {cfg.ConfigFilePath}");
            GUILayout.Space(4);

            bool dirty = false;
            _configScroll = GUILayout.BeginScrollView(_configScroll, "box", GUILayout.ExpandHeight(true));
            foreach (var prop in cfg.GetConfigProperties())
            {
                var attr = prop.GetCustomAttribute<ConfigOptionAttribute>();
                if (attr == null) continue;

                GUILayout.BeginVertical("box");
                var current = prop.GetValue(cfg);

                if (attr is ConfigToggleAttribute && prop.PropertyType == typeof(bool))
                {
                    bool cur = (bool)current;
                    bool next = GUILayout.Toggle(cur, " " + attr.Label);
                    if (next != cur) { prop.SetValue(cfg, next); dirty = true; }
                }
                else if (attr is ConfigSliderAttribute slider && prop.PropertyType == typeof(float))
                {
                    float cur = (float)current;
                    GUILayout.Label($"{attr.Label}: {cur:0.00}");
                    float next = GUILayout.HorizontalSlider(cur, slider.Min, slider.Max);
                    if (Mathf.Abs(next - cur) > 0.001f) { prop.SetValue(cfg, next); dirty = true; }
                }
                else if (attr is ConfigIntAttribute intAttr && prop.PropertyType == typeof(int))
                {
                    int cur = (int)current;
                    var draftKey = $"{cfg.ModId}.{prop.Name}";
                    if (!_intDrafts.TryGetValue(draftKey, out var draft))
                    {
                        draft = cur.ToString();
                        _intDrafts[draftKey] = draft;
                    }

                    GUILayout.BeginHorizontal();
                    GUILayout.Label(attr.Label, GUILayout.Width(160));
                    if (GUILayout.Button("-", GUILayout.Width(24)))
                    {
                        int dec = Mathf.Clamp(cur - 1, intAttr.Min, intAttr.Max);
                        if (dec != cur) { prop.SetValue(cfg, dec); dirty = true; }
                        _intDrafts[draftKey] = dec.ToString();
                    }

                    var nextDraft = GUILayout.TextField(draft, GUILayout.Width(90));
                    if (nextDraft != draft)
                    {
                        _intDrafts[draftKey] = nextDraft;
                        if (int.TryParse(nextDraft, out var parsed) && parsed >= intAttr.Min && parsed <= intAttr.Max)
                        {
                            if (parsed != cur) { prop.SetValue(cfg, parsed); dirty = true; }
                        }
                    }

                    if (GUILayout.Button("+", GUILayout.Width(24)))
                    {
                        int inc = Mathf.Clamp(cur + 1, intAttr.Min, intAttr.Max);
                        if (inc != cur) { prop.SetValue(cfg, inc); dirty = true; }
                        _intDrafts[draftKey] = inc.ToString();
                    }

                    if (GUILayout.Button("Set", GUILayout.Width(38)))
                    {
                        if (int.TryParse(_intDrafts[draftKey], out var parsed))
                        {
                            int clamped = Mathf.Clamp(parsed, intAttr.Min, intAttr.Max);
                            if (clamped != cur) { prop.SetValue(cfg, clamped); dirty = true; }
                            _intDrafts[draftKey] = clamped.ToString();
                        }
                        else
                        {
                            _intDrafts[draftKey] = cur.ToString();
                        }
                    }
                    GUILayout.EndHorizontal();
                }
                else if (attr is ConfigDropdownAttribute dd && prop.PropertyType == typeof(string) && dd.Options.Length > 0)
                {
                    string cur = current as string ?? dd.Options[0];
                    int idx = Array.IndexOf(dd.Options, cur);
                    if (idx < 0) idx = 0;
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(attr.Label, GUILayout.Width(180));
                    if (GUILayout.Button("<", GUILayout.Width(26))) { idx = (idx - 1 + dd.Options.Length) % dd.Options.Length; prop.SetValue(cfg, dd.Options[idx]); dirty = true; }
                    GUILayout.Label(dd.Options[idx]);
                    if (GUILayout.Button(">", GUILayout.Width(26))) { idx = (idx + 1) % dd.Options.Length; prop.SetValue(cfg, dd.Options[idx]); dirty = true; }
                    GUILayout.EndHorizontal();
                }
                else if (prop.PropertyType == typeof(string))
                {
                    string cur = current as string ?? "";
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(attr.Label, GUILayout.Width(180));
                    string next = GUILayout.TextField(cur);
                    if (next != cur) { prop.SetValue(cfg, next); dirty = true; }
                    GUILayout.EndHorizontal();
                }

                if (!string.IsNullOrWhiteSpace(attr.Description))
                {
                    GUI.color = new Color(0.8f, 0.8f, 0.8f);
                    GUILayout.Label($"  {attr.Description}");
                    GUI.color = Color.white;
                }
                GUILayout.EndVertical();
            }
            GUILayout.EndScrollView();

            if (dirty)
            {
                cfg.Save();
                cfg.NotifyChanged();
            }

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Reset Defaults", GUILayout.Height(26)))
            {
                cfg.ResetToDefaults();
                _intDrafts.Clear();
            }
            if (GUILayout.Button("Save & Close", GUILayout.Height(26)))
            {
                // Commit and clamp any pending integer drafts before saving
                bool committedDraft = false;
                foreach (var prop in cfg.GetConfigProperties())
                {
                    var intAttr = prop.GetCustomAttribute<ConfigIntAttribute>();
                    if (intAttr != null && prop.PropertyType == typeof(int))
                    {
                        var draftKey = $"{cfg.ModId}.{prop.Name}";
                        if (_intDrafts.TryGetValue(draftKey, out var d) && int.TryParse(d, out var parsed))
                        {
                            int clamped = Mathf.Clamp(parsed, intAttr.Min, intAttr.Max);
                            if (clamped != (int)prop.GetValue(cfg))
                            {
                                prop.SetValue(cfg, clamped);
                                committedDraft = true;
                            }
                        }
                    }
                }
                cfg.Save();
                if (committedDraft) cfg.NotifyChanged();
                _intDrafts.Clear();
                _activeConfig = null;
            }
            GUILayout.EndHorizontal();

            GUILayout.EndVertical();
            GUI.DragWindow(new Rect(0, 0, 10000, 22));
        }

        private void DrawConsoleWindow(int id)
        {
            GUILayout.BeginVertical();

            _consoleScroll = GUILayout.BeginScrollView(_consoleScroll, "box", GUILayout.ExpandHeight(true));
            foreach (var line in _consoleOutput)
            {
                GUILayout.Label(line);
            }
            GUILayout.EndScrollView();

            GUILayout.BeginHorizontal();
            GUI.SetNextControlName("ModTheDiceConsoleInput");
            _consoleInput = GUILayout.TextField(_consoleInput, GUILayout.ExpandWidth(true));

            bool submit = GUILayout.Button("Run", GUILayout.Width(64));
            if (Event.current.type == EventType.KeyDown &&
                (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter) &&
                GUI.GetNameOfFocusedControl() == "ModTheDiceConsoleInput")
            {
                submit = true;
                Event.current.Use();
            }

            if (submit && !string.IsNullOrWhiteSpace(_consoleInput))
            {
                var cmd = _consoleInput.Trim();
                _consoleInput = "";
                PrintConsole($"> {cmd}");
                foreach (var line in ConsoleCommands.Execute(cmd))
                {
                    PrintConsole(line);
                }
            }

            if (GUILayout.Button("Clear", GUILayout.Width(58)))
            {
                _consoleOutput.Clear();
            }
            if (GUILayout.Button("Close", GUILayout.Width(58)))
            {
                _showConsoleWindow = false;
            }
            GUILayout.EndHorizontal();

            GUILayout.EndVertical();
            GUI.DragWindow(new Rect(0, 0, 10000, 22));
        }

        private void PrintConsole(string msg)
        {
            _consoleOutput.Add(msg);
            if (_consoleOutput.Count > 250)
            {
                _consoleOutput.RemoveAt(0);
            }
            _consoleScroll.y = float.MaxValue;
        }
    }
}
