using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Card;
using Command;
using GameData;
using ModTheDice.Localization;
using ModTheDice.Logging;
using ModTheDice.Modding;
using ModTheDice.Patches;
using ModTheDice.Registries;
using Relic;
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using World;

namespace ModTheDice.UI
{
    public readonly struct CompletionItem
    {
        public string Value { get; }
        public string Hint { get; }

        public CompletionItem(string value, string hint = "")
        {
            Value = value;
            Hint = hint;
        }
    }

    public sealed class ConsoleCommandMetadata
    {
        public string Name { get; }
        public string Usage { get; }
        public string Description { get; }
        public Func<string[], string> Handler { get; }
        public Func<string[], int, IEnumerable<CompletionItem>>? Completer { get; }

        public ConsoleCommandMetadata(
            string name,
            string usage,
            string description,
            Func<string[], string> handler,
            Func<string[], int, IEnumerable<CompletionItem>>? completer = null)
        {
            Name = name;
            Usage = usage;
            Description = description;
            Handler = handler;
            Completer = completer;
        }
    }

    /// <summary>
    /// Shared command execution & autocompletion registry used by the built-in F9 console,
    /// external console mods (like ModernConsole), and the MCP Debug Bridge.
    /// Must be invoked on the Unity main thread.
    /// </summary>
    public static class ConsoleCommands
    {
        private static readonly Dictionary<string, ConsoleCommandMetadata> Commands =
            new Dictionary<string, ConsoleCommandMetadata>(StringComparer.OrdinalIgnoreCase);

        private static bool _builtInsRegistered;

        /// <summary>
        /// Fired on the Unity main thread whenever an asynchronous console command (such as mod_preview or install_mod)
        /// produces delayed output. Built-in and external consoles can subscribe to display live results.
        /// </summary>
        public static event Action<string>? OnAsyncOutput;

        private static void EmitAsyncOutput(string message)
        {
            ModTheDicePlugin.RunOnMainThread(() =>
            {
                ModLog.Info($"[Console] {message}");
                try { OnAsyncOutput?.Invoke(message); } catch { }
            });
        }

        static ConsoleCommands()
        {
            EnsureBuiltIns();
        }

        public static void RegisterCommand(string name, Func<string[], string> handler)
            => RegisterCommand(name, name, "Custom mod command", handler, null);

        public static void RegisterCommand(string name, Action<string[]> handler)
            => RegisterCommand(name, name, "Custom mod command", args => { handler(args); return "OK"; }, null);

        public static void RegisterCommand(
            string name,
            string usage,
            string description,
            Func<string[], string> handler,
            Func<string[], int, IEnumerable<CompletionItem>>? completer = null)
        {
            if (string.IsNullOrWhiteSpace(name) || handler == null) return;
            EnsureBuiltIns();
            var trimmed = name.Trim();
            Commands[trimmed] = new ConsoleCommandMetadata(trimmed, usage, description, handler, completer);
        }

        public static IReadOnlyCollection<ConsoleCommandMetadata> GetAllCommands()
        {
            EnsureBuiltIns();
            return Commands.Values.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static bool TryGetCommand(string name, out ConsoleCommandMetadata meta)
        {
            EnsureBuiltIns();
            return Commands.TryGetValue(name, out meta);
        }

        /// <summary>
        /// Returns contextual completion candidates for a command name or its arguments.
        /// </summary>
        public static List<CompletionItem> GetCompletions(string commandName, string[] argsSoFar, int argIndex, string currentPrefix)
        {
            EnsureBuiltIns();
            var results = new List<CompletionItem>();

            if (argIndex < 0)
            {
                foreach (var cmd in Commands.Values.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrEmpty(currentPrefix) ||
                        cmd.Name.StartsWith(currentPrefix, StringComparison.OrdinalIgnoreCase) ||
                        cmd.Name.IndexOf(currentPrefix, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        results.Add(new CompletionItem(cmd.Name, cmd.Description));
                    }
                }
                return PrioritizePrefix(results, currentPrefix);
            }

            if (Commands.TryGetValue(commandName, out var meta) && meta.Completer != null)
            {
                try
                {
                    foreach (var item in meta.Completer(argsSoFar, argIndex))
                    {
                        if (string.IsNullOrEmpty(currentPrefix) ||
                            item.Value.IndexOf(currentPrefix, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            (!string.IsNullOrEmpty(item.Hint) && item.Hint.IndexOf(currentPrefix, StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            results.Add(item);
                        }
                    }
                }
                catch (Exception ex)
                {
                    ModLog.Debug($"Completer for '{commandName}' failed: {ex.Message}");
                }
            }

            return PrioritizePrefix(results, currentPrefix);
        }

        private static List<CompletionItem> PrioritizePrefix(List<CompletionItem> items, string prefix)
        {
            if (string.IsNullOrEmpty(prefix)) return items.Take(60).ToList();
            return items
                .OrderByDescending(i => i.Value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ThenBy(i => i.Value.Length)
                .ThenBy(i => i.Value, StringComparer.OrdinalIgnoreCase)
                .Take(60)
                .ToList();
        }

        public static List<string> Execute(string raw)
        {
            EnsureBuiltIns();
            var output = new List<string>();
            if (string.IsNullOrWhiteSpace(raw)) return output;

            // Support semicolon-chained commands: e.g. "mana Red 1; play_card SampleDiceStrikeCard 0"
            var segments = SplitChainedCommands(raw);
            foreach (var seg in segments)
            {
                ExecuteSingle(seg, output);
            }
            return output;
        }

        private static List<string> SplitChainedCommands(string raw)
        {
            var list = new List<string>();
            bool inQuotes = false;
            int start = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] == '"') inQuotes = !inQuotes;
                else if (raw[i] == ';' && !inQuotes)
                {
                    var s = raw.Substring(start, i - start).Trim();
                    if (!string.IsNullOrEmpty(s)) list.Add(s);
                    start = i + 1;
                }
            }
            var tail = raw.Substring(start).Trim();
            if (!string.IsNullOrEmpty(tail)) list.Add(tail);
            return list;
        }

        private static void ExecuteSingle(string raw, List<string> output)
        {
            var parts = Tokenize(raw);
            if (parts.Count == 0) return;

            var cmd = parts[0];
            var args = parts.Skip(1).ToArray();

            try
            {
                if (Commands.TryGetValue(cmd, out var meta))
                {
                    var res = meta.Handler(args);
                    if (!string.IsNullOrEmpty(res))
                    {
                        foreach (var ln in res.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
                        {
                            output.Add(ln);
                        }
                    }
                    return;
                }

                output.Add($"Unknown command '{cmd}'. Type 'help' for usage.");
            }
            catch (Exception ex)
            {
                output.Add($"Command error: {ex.Message}");
                ModLog.Error(ex, $"Console command '{raw}' failed");
            }
        }

        public static List<string> Tokenize(string input)
        {
            var tokens = new List<string>();
            if (string.IsNullOrWhiteSpace(input)) return tokens;

            var current = new System.Text.StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (c == '"')
                {
                    inQuotes = !inQuotes;
                }
                else if (char.IsWhiteSpace(c) && !inQuotes)
                {
                    if (current.Length > 0)
                    {
                        tokens.Add(current.ToString());
                        current.Clear();
                    }
                }
                else
                {
                    current.Append(c);
                }
            }
            if (current.Length > 0) tokens.Add(current.ToString());
            return tokens;
        }

        private static void EnsureBuiltIns()
        {
            if (_builtInsRegistered) return;
            _builtInsRegistered = true;

            RegisterInternal("help", "help [command]", "List all commands or show usage for a command", args =>
            {
                if (args.Length > 0 && Commands.TryGetValue(args[0], out var single))
                {
                    return $"{single.Usage} - {single.Description}";
                }
                var lines = new List<string> { "Available commands (use Tab for autocomplete, ';' to chain):" };
                foreach (var c in Commands.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                {
                    lines.Add($"  {c.Usage,-28} - {c.Description}");
                }
                return string.Join("\n", lines);
            }, (args, idx) => idx == 0 ? Commands.Values.Select(c => new CompletionItem(c.Name, c.Description)) : Array.Empty<CompletionItem>());

            RegisterInternal("status", "status", "Show scene, mods, patches, save profile, and manager state", _ =>
            {
                var lines = new List<string>
                {
                    $"Scene: {SceneManager.GetActiveScene().name}",
                    $"Mods : {ModManager.GetLoadedMods().Count}/{ModManager.GetAllMods().Count} loaded (AffectsGameplay={ModManager.HasGameplayAffectingMods})",
                    $"Save : {(SaveIsolationPatches.IsSaveIsolated ? "MODDED" : "VANILLA")} ({SaveIsolationPatches.ActiveSaveFolder})",
                    $"Managers: CardDataManager={(CardDataManager.Instance != null)}, DataManager={(DataManager.Instance != null)}, RelicManager={(RelicManager.Instance != null)}",
                    $"Queued Content: Cards={ContentRegistry.Instance.RegisteredCards.Count}, Relics={ContentRegistry.Instance.RegisteredRelics.Count}, Abilities={ContentRegistry.Instance.RegisteredAbilities.Count}, CustomTypes={ModTypeResolver.RegisteredAliasCount}",
                    "Patches: " + string.Join(", ", ModTheDicePlugin.PatchCounts.Select(kv => $"{kv.Key}={kv.Value}"))
                };
                return string.Join("\n", lines);
            });

            RegisterInternal("mods", "mods", "List all discovered mods and their load state", _ =>
            {
                var lines = ModManager.GetAllMods()
                    .Select(m => $"  [{m.State}] {m.Id} v{m.Version} (gameplay={m.Manifest.AffectsGameplay}){(string.IsNullOrEmpty(m.ErrorMessage) ? "" : " ERR: " + m.ErrorMessage)}")
                    .ToList();
                return lines.Count > 0 ? string.Join("\n", lines) : "No mods discovered.";
            });

            RegisterInternal("mod_preview", "mod_preview <github_url_or_owner/repo>", "Inspect the latest GitHub release for a mod without installing (async, non-blocking)", args =>
            {
                if (args.Length == 0) return "Usage: mod_preview <https://github.com/owner/repo | owner/repo>";
                var url = args[0];
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var preview = await ModDownloader.FetchReleasePreviewAsync(url).ConfigureAwait(false);
                        EmitAsyncOutput($"[mod_preview] Repo: {preview.Owner}/{preview.Repo} | Tag: {preview.TagName} | Asset: {preview.AssetName} ({ModDownloader.FormatBytes(preview.AssetSizeBytes)}) | URL: {preview.AssetDownloadUrl}");
                    }
                    catch (Exception ex)
                    {
                        EmitAsyncOutput($"[mod_preview] Failed for '{url}': {ex.Message}");
                    }
                });
                return $"Fetching release preview for '{url}' in background... Results will appear in console/logs shortly.";
            }, (args, idx) => idx == 0 ? ModDownloader.OfficialFeaturedMods.Select(m => new CompletionItem(m.RepoSlug, m.DisplayName)) : Array.Empty<CompletionItem>());

            RegisterInternal("install_mod", "install_mod <github_url_or_owner/repo>", "Download and install/update a mod directly from GitHub Releases (async, non-blocking)", args =>
            {
                if (args.Length == 0) return "Usage: install_mod <https://github.com/owner/repo | owner/repo | .zip url>";
                var url = args[0];
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var res = await ModDownloader.InstallFromGitHubAsync(
                            url,
                            onStatus: status => EmitAsyncOutput($"[install_mod] {status}")
                        ).ConfigureAwait(false);

                        EmitAsyncOutput(res.Success
                            ? $"[install_mod][OK] {res.Message} (path={res.InstalledPath})"
                            : $"[install_mod][FAIL] {res.Error}");
                    }
                    catch (Exception ex)
                    {
                        EmitAsyncOutput($"[install_mod][FAIL] {ex.Message}");
                    }
                });
                return $"Downloading & installing '{url}' in background... Progress will appear in console/logs.";
            }, (args, idx) => idx == 0 ? ModDownloader.OfficialFeaturedMods.Select(m => new CompletionItem(m.RepoSlug, m.DisplayName)) : Array.Empty<CompletionItem>());

            RegisterInternal("start_run", "start_run", "Start a new run directly from Main Menu", _ =>
            {
                var menu = UnityEngine.Object.FindObjectOfType<MainMenu>();
                if (menu == null) return "MainMenu not found in current scene.";
                var newGameMethod = HarmonyLib.AccessTools.Method(typeof(MainMenu), "NewGameAnyway")
                                    ?? HarmonyLib.AccessTools.Method(typeof(MainMenu), "Play");
                if (newGameMethod == null) return "Could not find MainMenu.NewGameAnyway/Play.";
                newGameMethod.Invoke(menu, null);
                return $"Invoked MainMenu.{newGameMethod.Name}().";
            });

            RegisterInternal("skip_dialogue", "skip_dialogue", "Immediately finish active TachiE dialogue", _ =>
            {
                var dlgBuilders = UnityEngine.Object.FindObjectsOfType<TachiEDialogue.TachiEDialogueBuilder>(false);
                if (dlgBuilders.Length == 0) return "No active TachiEDialogueBuilder found.";
                var endDlg = HarmonyLib.AccessTools.Method(typeof(TachiEDialogue.TachiEDialogueBuilder), "EndDialogueScene");
                foreach (var db in dlgBuilders) endDlg?.Invoke(db, null);
                return $"Ended {dlgBuilders.Length} active TachiEDialogueBuilder(s).";
            });

            RegisterInternal("depart", "depart", "Leave WorldBetween desk and begin the campaign map", _ =>
            {
                var desk = UnityEngine.Object.FindObjectOfType<SmallGames.WorldBetween.SmallGameMainMenu>();
                if (desk == null) return "SmallGameMainMenu (WorldBetween desk) not found.";
                var lines = new List<string>();
                if (desk.mainMenuSmallGameColorEs == null || desk.mainMenuSmallGameColorEs.Count < 3)
                {
                    desk.mainMenuSmallGameColorEs = new List<ColorE> { ColorE.Purple, ColorE.Red, ColorE.Blue };
                    lines.Add("Auto-selected default 3-color class: Purple + Red + Blue.");
                }
                var leaveMethod = HarmonyLib.AccessTools.Method(typeof(SmallGames.WorldBetween.SmallGameMainMenu), "LeaveHomeAndNewRoundGameInitialize");
                if (leaveMethod == null) return "LeaveHomeAndNewRoundGameInitialize not found.";
                leaveMethod.Invoke(desk, null);
                lines.Add("Invoked SmallGameMainMenu.LeaveHomeAndNewRoundGameInitialize().");
                return string.Join("\n", lines);
            });

            RegisterInternal("list_encounters", "list_encounters [filter]", "List EncounterEnemySO names for battle testing", args =>
            {
                var f = args.Length > 0 ? args[0] : "";
                var all = Resources.LoadAll<Combat.EncounterEnemySO>("ScriptableObjects/EnemyEncounter") ?? Array.Empty<Combat.EncounterEnemySO>();
                var matched = all.Where(e => e != null && (string.IsNullOrEmpty(f) || e.name.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0)).Take(40).ToList();
                var lines = new List<string> { $"Showing {matched.Count} encounter(s) (total {all.Length}):" };
                foreach (var e in matched) lines.Add($"  - {e.name}");
                return string.Join("\n", lines);
            });

            RegisterInternal("battle", "battle [encounterName]", "Enter a real battle immediately", args =>
            {
                var encQuery = args.Length > 0 ? args[0] : "";
                var encList = Resources.LoadAll<Combat.EncounterEnemySO>("ScriptableObjects/EnemyEncounter") ?? Array.Empty<Combat.EncounterEnemySO>();
                Combat.EncounterEnemySO? chosen = !string.IsNullOrEmpty(encQuery)
                    ? encList.FirstOrDefault(e => e != null && e.name.Equals(encQuery, StringComparison.OrdinalIgnoreCase))
                      ?? encList.FirstOrDefault(e => e != null && e.name.IndexOf(encQuery, StringComparison.OrdinalIgnoreCase) >= 0)
                    : encList.FirstOrDefault(e => e != null && e.name.IndexOf("Goblin", StringComparison.OrdinalIgnoreCase) >= 0)
                      ?? encList.FirstOrDefault(e => e != null);
                if (chosen == null) return $"Encounter '{encQuery}' not found.";
                var sceneInfo = new CommandTransitToSpecificScene.GameSceneInfo
                {
                    SceneType = CommandTransitToSpecificScene.GameSceneType.Battle,
                    EncounterEnemySo = chosen
                };
                PlayerCommandHandler.Instance?.AddCommand(new CommandTransitToSpecificScene(sceneInfo), true);
                return $"Enqueued CommandTransitToSpecificScene(Battle: '{chosen.name}').";
            }, (args, idx) => idx == 0
                ? (Resources.LoadAll<Combat.EncounterEnemySO>("ScriptableObjects/EnemyEncounter") ?? Array.Empty<Combat.EncounterEnemySO>())
                    .Where(e => e != null).Select(e => new CompletionItem(e.name, "Encounter"))
                : Array.Empty<CompletionItem>());

            RegisterInternal("kill_enemies", "kill_enemies", "Defeat all living enemies in current battle", _ =>
            {
                var activeEnemies = Combat.EnemyManager.Instance?.GetAllEnemy()?.Where(e => e != null && !e.isDead).ToList();
                if (activeEnemies == null || activeEnemies.Count == 0) return "No living enemies found.";
                foreach (var e in activeEnemies)
                {
                    var killDmg = new Combat.Damage(e.GetHealthPoint() + 999, Combat.CharacterPlayer.Instance as Combat.ICanDealDamage, e, Combat.DamageSourceType.IndirectDamage, Combat.DamageSpecialType.DirectLoseLife);
                    e.TakeDamage(killDmg);
                }
                return $"Defeated {activeEnemies.Count} enemy(s).";
            });

            RegisterInternal("debug_loot", "debug_loot", "Inspect campaign color pool and sample card drops", _ =>
            {
                var cmMgr = Combat.CampaignManager.Instance;
                if (cmMgr == null) return "CampaignManager not active.";
                var usedColors = cmMgr.GetCampaignUsedColorE() ?? Array.Empty<ColorE>();
                var poolCount = cmMgr.campaignCardPools?.Count ?? 0;
                var lines = new List<string>
                {
                    $"CampaignUsedColors: [{string.Join(", ", usedColors)}]",
                    $"CampaignCardPool  : {poolCount} card(s)"
                };
                if (Loot.LootManager.Instance != null)
                {
                    var testPool = new Loot.ElementPoolWithProbability<Loot.GenRandomCardInfo>
                    {
                        elementWithProbability = new[]
                        {
                            new Loot.ElementWithProbability<Loot.GenRandomCardInfo>
                            {
                                element = new Loot.GenRandomCardInfo
                                {
                                    cardPool = Loot.CardPool.CampaignPool,
                                    cardRequirementCheckInfo = new CardRequirementCheckInfo(new[] { Rarity.Normal, Rarity.Uncommon, Rarity.Rare })
                                },
                                probability = 100
                            }
                        }
                    };
                    var rolled = Loot.LootManager.Instance.GenRandomCardByProbabilityPool(testPool, 3, UnityEngine.Random.Range(1, 999999));
                    lines.Add("Sample CampaignPool Drop (3 cards): " + string.Join(", ", rolled.Select(c => c != null ? c.cardName : "NULL")));
                }
                return string.Join("\n", lines);
            });

            RegisterInternal("validate_mods", "validate_mods", "Run static validator for localization/SmartFormat/factory issues", _ =>
            {
                var issues = Diagnostics.ModValidator.ValidateAll();
                if (issues.Count == 0) return "Validation PASSED: 0 errors, 0 warnings across all loaded mods!";
                var lines = new List<string> { $"Validation found {issues.Count} issue(s):" };
                foreach (var iss in issues) lines.Add("  " + iss);
                return string.Join("\n", lines);
            });

            RegisterInternal("mana", "mana <ColorE> [amount]", "Add battle mana (Red/Blue/Green/Purple/Void)", args =>
            {
                var colorName = args.Length > 0 ? args[0] : "Red";
                int manaAmt = args.Length > 1 && int.TryParse(args[1], out var ma) ? ma : 1;
                if (!Enum.TryParse<ColorE>(colorName, true, out var colorE)) return $"Invalid ColorE '{colorName}'.";
                if (Combat.ManaManager.Instance == null) return "ManaManager not active.";
                Combat.ManaManager.Instance.GenerateManaS(colorE, manaAmt);
                return $"Generated {manaAmt} {colorE} mana.";
            }, (args, idx) => idx == 0
                ? Enum.GetNames(typeof(ColorE)).Select(n => new CompletionItem(n, "Mana Color"))
                : Array.Empty<CompletionItem>());

            RegisterInternal("play_card", "play_card <cardName> [enemyIdx]", "Cast a card from Hand targeting enemy[idx]", args =>
            {
                if (args.Length < 1) return "Usage: play_card <cardName> [enemyIndex]";
                if (Combat.CardManager.Instance == null) return "CardManager not active.";
                var handCard = Combat.CardManager.Instance.GetAllPlayerCards()
                    .FirstOrDefault(c => c != null && c.GetCardPlace() == CardPlace.Hand &&
                                         c.CardName.Equals(args[0], StringComparison.OrdinalIgnoreCase));
                if (handCard == null) return $"Card '{args[0]}' not found in Hand.";
                int enemyIdx = args.Length > 1 && int.TryParse(args[1], out var ei) ? ei : 0;
                var enemies = Combat.EnemyManager.Instance?.GetAllEnemy()?.Where(e => e != null && !e.isDead).ToList();
                if (enemies != null && enemies.Count > enemyIdx)
                {
                    var targetField = HarmonyLib.AccessTools.Field(typeof(CardBase), "_targetCharacter");
                    targetField?.SetValue(handCard, enemies[enemyIdx]);
                }
                var tryUse = HarmonyLib.AccessTools.Method(typeof(Combat.CardManager), "TryToUseCard");
                var used = tryUse != null && (bool)tryUse.Invoke(Combat.CardManager.Instance, new object[] { handCard });
                return $"TryToUseCard('{handCard.CardName}', enemyIdx={enemyIdx}) => {used}";
            }, (args, idx) =>
            {
                if (idx != 0) return Array.Empty<CompletionItem>();
                try
                {
                    var cm = Combat.CardManager.Instance;
                    if (cm == null) return Array.Empty<CompletionItem>();
                    return cm.GetAllPlayerCards()
                        .Where(c => c != null && c.GetCardPlace() == CardPlace.Hand)
                        .Select(c => c.CardName)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Select(n => new CompletionItem(n, TryGetLoc("CardName", n)));
                }
                catch { return Array.Empty<CompletionItem>(); }
            });

            RegisterInternal("card", "card <cardName> [amount]", "Add a card to player's hand", args =>
            {
                if (args.Length < 1) return "Usage: card <cardName> [amount]";
                if (CardDataManager.Instance == null) return "CardDataManager not initialized yet.";
                var cardSo = CardDataManager.Instance.GetCardSoByName(args[0]);
                if (cardSo == null) return $"Card '{args[0]}' not found.";
                if (PlayerCommandHandler.Instance == null) return $"Found CardSo '{cardSo.cardName}', but PlayerCommandHandler is null (not in run).";
                int amt = args.Length > 1 && int.TryParse(args[1], out var a) ? Mathf.Clamp(a, 1, 20) : 1;
                var addCardCmd = new SubCommandAddCardToPlayer(cardSo.CardInfo, CardPlace.Hand, amt, null, false, false, false);
                PlayerCommandHandler.Instance.EnqueueSubCommand(addCardCmd, true);
                return $"Enqueued SubCommandAddCardToPlayer('{cardSo.cardName}' x{amt}).";
            }, (args, idx) => idx == 0 ? CompleteCardNames() : Array.Empty<CompletionItem>());

            RegisterInternal("relic", "relic <relicName>", "Grant a relic to the player", args =>
            {
                if (args.Length < 1) return "Usage: relic <relicName>";
                var relicSo = DataManager.Instance?.GetRelicDataManager()?.GetRelicSo(args[0]);
                if (relicSo == null) return $"Relic '{args[0]}' not found.";
                if (RelicManager.Instance == null) return $"Found RelicSo '{relicSo.relicInfo.relicName}', but RelicManager is null (not in run).";
                RelicManager.Instance.GenerateAndGainNewRelic(relicSo.relicInfo);
                return $"Granted relic '{relicSo.relicInfo.relicName}'.";
            }, (args, idx) => idx == 0 ? CompleteRelicNames() : Array.Empty<CompletionItem>());

            RegisterInternal("gold", "gold <amount>", "Add gold in current run", args =>
            {
                if (args.Length < 1 || !int.TryParse(args[0], out var goldAmt)) return "Usage: gold <amount>";
                if (MoneyManager.Instance == null) return "MoneyManager not active (not in run).";
                MoneyManager.Instance.AddMoney(goldAmt);
                return $"Added {goldAmt} gold.";
            });

            RegisterInternal("list_cards", "list_cards [filter]", "Search loaded CardSo names", args =>
            {
                var cardFilter = args.Length > 0 ? args[0] : "";
                var cards = CardDataManager.Instance?.GetAllCardsCardDateCollectionsInGame() ?? Array.Empty<CardSo>();
                var matched = cards
                    .Where(c => c != null && (string.IsNullOrEmpty(cardFilter) || c.cardName.IndexOf(cardFilter, StringComparison.OrdinalIgnoreCase) >= 0))
                    .Take(40).ToList();
                var lines = new List<string> { $"Showing {matched.Count} card(s) matching '{cardFilter}' (total in manager: {cards.Length}):" };
                foreach (var c in matched) lines.Add($"  - {c.cardName} ({c.CardInfo.rarity})");
                return string.Join("\n", lines);
            });

            RegisterInternal("list_relics", "list_relics [filter]", "Search loaded RelicSo names", args =>
            {
                var relicFilter = args.Length > 0 ? args[0] : "";
                var relics = DataManager.Instance?.GetRelicDataManager()?.GetAllInGameRelicSo() ?? Array.Empty<RelicSo>();
                var matched = relics
                    .Where(r => r?.relicInfo != null && (string.IsNullOrEmpty(relicFilter) || r.relicInfo.relicName.IndexOf(relicFilter, StringComparison.OrdinalIgnoreCase) >= 0))
                    .Take(40).ToList();
                var lines = new List<string> { $"Showing {matched.Count} relic(s) matching '{relicFilter}' (total in manager: {relics.Length}):" };
                foreach (var r in matched) lines.Add($"  - {r.relicInfo.relicName} ({r.relicInfo.relicRarity})");
                return string.Join("\n", lines);
            });

            RegisterInternal("list_ui", "list_ui [filter]", "List active UI buttons in current scene", args =>
            {
                var uiFilter = args.Length > 0 ? string.Join(" ", args) : "";
                var buttons = UnityEngine.Object.FindObjectsOfType<Button>(false);
                var lines = new List<string>();
                foreach (var btn in buttons)
                {
                    if (!btn.gameObject.activeInHierarchy) continue;
                    var label = GetButtonLabel(btn);
                    if (!string.IsNullOrEmpty(uiFilter) &&
                        btn.name.IndexOf(uiFilter, StringComparison.OrdinalIgnoreCase) < 0 &&
                        label.IndexOf(uiFilter, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    lines.Add($"  [Button] name='{btn.name}' text='{label}' interactable={btn.interactable}");
                    if (lines.Count >= 40) break;
                }
                return lines.Count > 0 ? string.Join("\n", lines) : "No matching active UnityEngine.UI.Button found.";
            });

            RegisterInternal("click_ui", "click_ui <textOrName>", "Click an active interactable Unity UI button", args =>
            {
                if (args.Length < 1) return "Usage: click_ui <textOrObjectName>";
                var target = string.Join(" ", args);
                return TryClickUiButton(target, out var matchedDesc)
                    ? $"Clicked UI button: {matchedDesc}"
                    : $"No active interactable button matching '{target}'.";
            }, (args, idx) => idx == 0
                ? UnityEngine.Object.FindObjectsOfType<Button>(false)
                    .Where(b => b.gameObject.activeInHierarchy && b.interactable)
                    .Select(b => new CompletionItem(b.name, GetButtonLabel(b)))
                : Array.Empty<CompletionItem>());

            RegisterInternal("inject_now", "inject_now", "Force re-inject queued mod content into live managers", _ =>
            {
                ModTheDicePlugin.EnsureContentInjectedIfManagersExist();
                return "Forced content injection into live managers.";
            });

            RegisterInternal("reload_loc", "reload_loc", "Hot-reload mod localization JSON files", _ =>
            {
                LocalizationManager.ReloadAllFromDisk();
                return "Reloaded localization tables.";
            });

            RegisterInternal("logs", "logs [count]", "Print recent ModTheDice log entries", args =>
            {
                int take = args.Length > 0 && int.TryParse(args[0], out var n) ? Mathf.Clamp(n, 1, 150) : 25;
                return string.Join("\n", ModLog.GetSnapshot().Reverse().Take(take).Reverse().Select(e => e.ToString()));
            });

            RegisterInternal("test_factories", "test_factories", "Test cross-assembly instantiation via vanilla EffectUtils & RelicManager", _ =>
            {
                var lines = new List<string>();
                try
                {
                    var effInfo = new Effects.EffectInfo
                    {
                        effectName = "SpecialEffect",
                        specialEffectString = "SampleDiceStrike",
                        effectTargetEnum = Effects.EffectTargetEnum.TargetOpponent,
                        isPositive = true,
                        effectNumberInfos = new List<RNumberInfo>
                        {
                            new RNumberInfo(9, false, "Normal", Array.Empty<DiceUtilities.DiceInfo>()),
                            new RNumberInfo(4, false, "Normal", Array.Empty<DiceUtilities.DiceInfo>())
                        }
                    };
                    var effObj = Utilities.EffectUtils.GenerateEffectFromEffectInfo(effInfo, null, Array.Empty<RollNumber.RNumber>(), false);
                    lines.Add($"EffectFactory('SampleDiceStrike') => {(effObj != null ? $"{effObj.GetType().FullName} (asm={effObj.GetType().Assembly.GetName().Name})" : "NULL")}");
                }
                catch (Exception ex) { lines.Add($"EffectFactory FAILED: {ex.Message}"); }

                try
                {
                    var relicSoTest = DataManager.Instance?.GetRelicDataManager()?.GetRelicSo("SampleLuckyCharm");
                    if (relicSoTest != null && RelicManager.Instance != null)
                    {
                        var genMethod = HarmonyLib.AccessTools.Method(typeof(RelicManager), "GenerateRelicEffectFromRelicInfo");
                        var relicObj = genMethod?.Invoke(RelicManager.Instance, new object[] { relicSoTest.relicInfo });
                        lines.Add($"RelicFactory('SampleLuckyCharm') => {(relicObj != null ? $"{relicObj.GetType().FullName} (asm={relicObj.GetType().Assembly.GetName().Name})" : "NULL")}");
                    }
                    else
                    {
                        lines.Add($"RelicFactory skipped: relicSo={(relicSoTest != null)}, RelicManager={(RelicManager.Instance != null)}");
                    }
                }
                catch (Exception ex) { lines.Add($"RelicFactory FAILED: {ex.Message}"); }
                return string.Join("\n", lines);
            });
        }

        private static void RegisterInternal(
            string name,
            string usage,
            string desc,
            Func<string[], string> handler,
            Func<string[], int, IEnumerable<CompletionItem>>? completer = null)
        {
            Commands[name] = new ConsoleCommandMetadata(name, usage, desc, handler, completer);
        }

        private static IEnumerable<CompletionItem> CompleteCardNames()
        {
            if (CardDataManager.Instance == null) yield break;
            foreach (var c in CardDataManager.Instance.GetAllCardsCardDateCollectionsInGame())
            {
                if (c != null && !string.IsNullOrEmpty(c.cardName))
                    yield return new CompletionItem(c.cardName, TryGetLoc("CardName", c.cardName));
            }
        }

        private static IEnumerable<CompletionItem> CompleteRelicNames()
        {
            var mgr = DataManager.Instance?.GetRelicDataManager();
            if (mgr == null) yield break;
            foreach (var r in mgr.GetAllInGameRelicSo())
            {
                if (r?.relicInfo != null && !string.IsNullOrEmpty(r.relicInfo.relicName))
                    yield return new CompletionItem(r.relicInfo.relicName, TryGetLoc("Relic", r.relicInfo.relicName));
            }
        }

        private static string TryGetLoc(string table, string key)
        {
            try
            {
                var ls = new LocalizedString(table, key);
                var s = ls.GetLocalizedString();
                return string.IsNullOrEmpty(s) || s.StartsWith("No translation found", StringComparison.OrdinalIgnoreCase) ? "" : s;
            }
            catch { return ""; }
        }

        public static string GetButtonLabel(Button btn)
        {
            var tmp = btn.GetComponentInChildren<TMP_Text>();
            if (tmp != null && !string.IsNullOrWhiteSpace(tmp.text)) return tmp.text.Trim();
            var legacy = btn.GetComponentInChildren<Text>();
            if (legacy != null && !string.IsNullOrWhiteSpace(legacy.text)) return legacy.text.Trim();
            return "";
        }

        public static bool TryClickUiButton(string query, out string matched)
        {
            matched = "";
            var buttons = UnityEngine.Object.FindObjectsOfType<Button>(false);
            foreach (var btn in buttons)
            {
                if (!btn.gameObject.activeInHierarchy || !btn.interactable) continue;
                var label = GetButtonLabel(btn);
                if (btn.name.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                    label.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                    btn.name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    label.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    btn.onClick.Invoke();
                    matched = $"{btn.name} ('{label}')";
                    return true;
                }
            }
            return false;
        }
    }
}
