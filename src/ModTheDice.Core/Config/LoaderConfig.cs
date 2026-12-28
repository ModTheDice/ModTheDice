using BepInEx.Configuration;
using UnityEngine;

namespace ModTheDice.Config
{
    public sealed class LoaderConfig
    {
        public ConfigEntry<bool> IsolateModdedSaves { get; }
        public ConfigEntry<bool> BlockSteamAchievementsWhenModded { get; }
        public ConfigEntry<bool> EnableAutoPatchAllFallback { get; }
        public ConfigEntry<bool> EnableVerboseLogging { get; }
        public ConfigEntry<KeyCode> ModsMenuHotkey { get; }
        public ConfigEntry<KeyCode> ConsoleHotkey { get; }
        public ConfigEntry<string> DisabledModIds { get; }
        public ConfigEntry<bool> EnableDebugBridge { get; }
        public ConfigEntry<int> DebugBridgePort { get; }
        public ConfigEntry<string> DebugBridgeToken { get; }

        public LoaderConfig(ConfigFile config)
        {
            IsolateModdedSaves = config.Bind(
                "Safety",
                "IsolateModdedSaves",
                true,
                "When any loaded mod has affects_gameplay=true, redirect saves to /MODDED_FULLVERSAVE/ (StS2 Modded Profile style).");

            BlockSteamAchievementsWhenModded = config.Bind(
                "Safety",
                "BlockSteamAchievementsWhenModded",
                true,
                "Prevent Steam achievements from unlocking when gameplay-affecting mods are active.");

            EnableAutoPatchAllFallback = config.Bind(
                "Loader",
                "EnableAutoPatchAllFallback",
                true,
                "StS2-style fallback: automatically call Harmony.PatchAll(assembly) if a mod DLL declares no [ModInitializer] or IDiceMod.");

            EnableVerboseLogging = config.Bind(
                "Loader",
                "EnableVerboseLogging",
                false,
                "Log detailed hook, registry, and localization diagnostics.");

            ModsMenuHotkey = config.Bind(
                "UI",
                "ModsMenuHotkey",
                KeyCode.F8,
                "Hotkey to toggle the in-game Mods manager panel.");

            ConsoleHotkey = config.Bind(
                "UI",
                "ConsoleHotkey",
                KeyCode.F9,
                "Hotkey to toggle the in-game Developer Console.");

            DisabledModIds = config.Bind(
                "Loader",
                "DisabledModIds",
                "",
                "Comma-separated list of Mod IDs disabled by the user (restart required to apply).");

            EnableDebugBridge = config.Bind(
                "Debug",
                "EnableDebugBridge",
                false,
                "Expose local-only authenticated HTTP debug bridge on 127.0.0.1 for ModTheDice MCP live inspection and automation. Keep false unless actively developing/debugging.");

            DebugBridgePort = config.Bind(
                "Debug",
                "DebugBridgePort",
                27182,
                "Localhost TCP port for ModTheDice Debug Bridge.");

            DebugBridgeToken = config.Bind(
                "Debug",
                "DebugBridgeToken",
                "",
                "Optional fixed bearer token for Debug Bridge authentication. Leave empty (recommended) to auto-generate a random per-session token at BepInEx/config/ModTheDice/debug_bridge.token.");
        }
    }
}
