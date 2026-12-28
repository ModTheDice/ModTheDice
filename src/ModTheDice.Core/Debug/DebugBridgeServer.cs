using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BepInEx;
using Card;
using Combat;
using Combat.BattleWorld;
using GameData;
using ModTheDice.Logging;
using ModTheDice.Modding;
using ModTheDice.Patches;
using ModTheDice.Registries;
using ModTheDice.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Relic;
using RollNumber;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using World;

namespace ModTheDice.Debug
{
    /// <summary>
    /// Localhost-only HTTP/JSON debug bridge embedded in ModTheDice.Core.
    /// Allows the external ModTheDice MCP server to inspect live game memory, run console commands,
    /// query registered cards/relics/battle state, and trigger UI actions safely on the Unity main thread.
    /// </summary>
    public sealed class DebugBridgeServer : MonoBehaviour
    {
        private const int MaxHeaderBytes = 65536;
        private const int MaxBodyBytes = 1024 * 1024; // 1 MB cap on request body

        private readonly ConcurrentQueue<Action> _mainThreadQueue = new ConcurrentQueue<Action>();
        private TcpListener? _listener;
        private Thread? _acceptThread;
        private volatile bool _running;
        private int _port;
        private string _authToken = "";
        private string? _tokenFilePath;
        private bool _generatedToken;

        private sealed class ParsedHttpRequest
        {
            public string Method { get; set; } = "";
            public string Path { get; set; } = "";
            public Dictionary<string, string> Query { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public string Body { get; set; } = "";
            public int ErrorStatus { get; set; }
            public string? ErrorMessage { get; set; }
        }

        private void Start()
        {
            _port = ModTheDicePlugin.LoaderConfig.DebugBridgePort.Value;
            InitializeAuthToken();

            try
            {
                _listener = new TcpListener(IPAddress.Loopback, _port);
                _listener.Start();
                _running = true;

                _acceptThread = new Thread(AcceptLoop)
                {
                    IsBackground = true,
                    Name = "ModTheDice_DebugBridge"
                };
                _acceptThread.Start();
                ModLog.Info($"Debug Bridge listening on http://127.0.0.1:{_port}/ (token auth enabled; token file: {_tokenFilePath ?? "configured"})");
            }
            catch (Exception ex)
            {
                ModLog.Error(ex, $"Failed to start Debug Bridge on port {_port}");
            }
        }

        private void InitializeAuthToken()
        {
            var configured = ModTheDicePlugin.LoaderConfig.DebugBridgeToken.Value?.Trim() ?? "";
            if (!string.IsNullOrEmpty(configured))
            {
                _authToken = configured;
                _generatedToken = false;
            }
            else
            {
                var bytes = new byte[32];
                using (var rng = RandomNumberGenerator.Create())
                {
                    rng.GetBytes(bytes);
                }
                var sb = new StringBuilder(bytes.Length * 2);
                foreach (var b in bytes) sb.Append(b.ToString("x2"));
                _authToken = sb.ToString();
                _generatedToken = true;
            }

            try
            {
                var dir = Path.Combine(Paths.ConfigPath, "ModTheDice");
                Directory.CreateDirectory(dir);
                _tokenFilePath = Path.Combine(dir, "debug_bridge.token");
                File.WriteAllText(_tokenFilePath, _authToken, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                ModLog.Warn($"Could not write Debug Bridge token file: {ex.Message}");
                _tokenFilePath = null;
            }
        }

        private void Update()
        {
            int processed = 0;
            while (processed < 32 && _mainThreadQueue.TryDequeue(out var work))
            {
                try { work(); }
                catch (Exception ex) { ModLog.Error(ex, "DebugBridge main-thread task threw"); }
                processed++;
            }
        }

        private void OnDestroy()
        {
            _running = false;
            try { _listener?.Stop(); } catch { }
            if (_generatedToken && !string.IsNullOrEmpty(_tokenFilePath))
            {
                try { if (File.Exists(_tokenFilePath)) File.Delete(_tokenFilePath); } catch { }
            }
        }

        private void AcceptLoop()
        {
            while (_running && _listener != null)
            {
                try
                {
                    var client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
                }
                catch (SocketException)
                {
                    if (!_running) break;
                }
                catch (Exception ex)
                {
                    if (_running) ModLog.Debug($"DebugBridge accept error: {ex.Message}");
                }
            }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 5000;
                    client.SendTimeout = 5000;
                    using var stream = client.GetStream();

                    var req = ReadHttpRequest(stream);
                    if (req.ErrorStatus != 0)
                    {
                        WriteJsonResponse(stream, req.ErrorStatus, new { ok = false, error = req.ErrorMessage ?? "Invalid request" });
                        return;
                    }
                    if (string.IsNullOrEmpty(req.Path)) return;

                    var (authStatus, authError) = ValidateSecurity(req);
                    if (authStatus != 200)
                    {
                        WriteJsonResponse(stream, authStatus, new { ok = false, error = authError });
                        return;
                    }

                    var (statusCode, responseObj) = InvokeOnMainThread(() => Dispatch(req.Method, req.Path, req.Query, req.Body), timeoutMs: 8000);
                    WriteJsonResponse(stream, statusCode, responseObj);
                }
                catch (Exception ex)
                {
                    try
                    {
                        using var stream = client.GetStream();
                        WriteJsonResponse(stream, 500, new { ok = false, error = ex.Message });
                    }
                    catch { }
                }
            }
        }

        private (int statusCode, string error) ValidateSecurity(ParsedHttpRequest req)
        {
            // 1. Block all cross-origin / browser-initiated requests (defeats CSRF including mode:'no-cors')
            if (req.Headers.ContainsKey("Origin"))
            {
                return (403, "Forbidden: browser Origin header is not allowed on Debug Bridge.");
            }
            if (req.Headers.TryGetValue("Sec-Fetch-Site", out var sfs) &&
                !string.Equals(sfs.Trim(), "none", StringComparison.OrdinalIgnoreCase))
            {
                return (403, "Forbidden: cross-site browser requests are not allowed on Debug Bridge.");
            }

            // 2. Validate Host header to defeat DNS rebinding
            if (req.Headers.TryGetValue("Host", out var hostHeader))
            {
                var h = hostHeader.Trim();
                bool hostOk =
                    string.Equals(h, $"127.0.0.1:{_port}", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(h, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(h, $"localhost:{_port}", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(h, "localhost", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(h, $"[::1]:{_port}", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(h, "[::1]", StringComparison.OrdinalIgnoreCase);
                if (!hostOk)
                {
                    return (403, $"Forbidden: invalid Host header '{h}'.");
                }
            }

            // 3. Require local authentication token via X-ModTheDice-Token or Authorization: Bearer <token>
            string? suppliedToken = null;
            if (req.Headers.TryGetValue("X-ModTheDice-Token", out var xTok))
            {
                suppliedToken = xTok.Trim();
            }
            else if (req.Headers.TryGetValue("Authorization", out var auth) &&
                     auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                suppliedToken = auth.Substring("Bearer ".Length).Trim();
            }

            if (string.IsNullOrEmpty(suppliedToken) || !FixedTimeEquals(suppliedToken!, _authToken))
            {
                return (401, "Unauthorized: missing or invalid X-ModTheDice-Token header.");
            }

            // 4. Enforce HTTP method & Content-Type per endpoint
            var lowerPath = req.Path.ToLowerInvariant();
            bool isMutating = lowerPath == "/console" || lowerPath == "/action/click_ui";
            if (isMutating)
            {
                if (!string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase))
                {
                    return (405, $"Method Not Allowed: '{req.Path}' requires POST.");
                }
                if (!req.Headers.TryGetValue("Content-Type", out var ct) ||
                    ct.IndexOf("application/json", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return (415, "Unsupported Media Type: POST endpoints require Content-Type: application/json.");
                }
            }
            else
            {
                if (!string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase))
                {
                    return (405, $"Method Not Allowed: '{req.Path}' requires GET.");
                }
            }

            return (200, "");
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null) return false;
            var ba = Encoding.UTF8.GetBytes(a);
            var bb = Encoding.UTF8.GetBytes(b);
            int diff = ba.Length ^ bb.Length;
            int min = Math.Min(ba.Length, bb.Length);
            for (int i = 0; i < min; i++)
            {
                diff |= ba[i] ^ bb[i];
            }
            return diff == 0;
        }

        private (int statusCode, object payload) InvokeOnMainThread(Func<object> func, int timeoutMs)
        {
            // Use TaskCompletionSource instead of a disposed ManualResetEventSlim so a late
            // main-thread completion after timeout never throws ObjectDisposedException.
            var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);

            _mainThreadQueue.Enqueue(() =>
            {
                try
                {
                    var res = func();
                    tcs.TrySetResult(res);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });

            if (!tcs.Task.Wait(timeoutMs))
            {
                return (504, new { ok = false, error = $"Main thread dispatch timed out after {timeoutMs}ms" });
            }

            if (tcs.Task.IsFaulted)
            {
                var ex = tcs.Task.Exception?.GetBaseException() ?? new Exception("Unknown main-thread error");
                return (500, new { ok = false, error = ex.Message, stack = ex.StackTrace });
            }

            return (200, tcs.Task.Result ?? new { ok = true });
        }

        private object Dispatch(string method, string path, Dictionary<string, string> query, string body)
        {
            switch (path.ToLowerInvariant())
            {
                case "/health":
                    return BuildHealthSnapshot();

                case "/inspect/mods":
                    return new
                    {
                        ok = true,
                        modsDirectory = ModManager.ModsDirectory,
                        affectsGameplay = ModManager.HasGameplayAffectingMods,
                        mods = ModManager.GetAllMods().Select(m => new
                        {
                            id = m.Id,
                            name = m.Name,
                            version = m.Version,
                            author = m.Manifest.Author,
                            state = m.State.ToString(),
                            affectsGameplay = m.Manifest.AffectsGameplay,
                            hasDll = m.Manifest.HasDll,
                            hasBundle = m.Manifest.HasBundle,
                            error = m.ErrorMessage
                        }).ToList()
                    };

                case "/inspect/cards":
                {
                    var filter = query.TryGetValue("filter", out var f) ? f : "";
                    var limit = query.TryGetValue("limit", out var l) && int.TryParse(l, out var li) ? Math.Min(li, 200) : 50;
                    var all = CardDataManager.Instance?.GetAllCardsCardDateCollectionsInGame() ?? Array.Empty<CardSo>();
                    var rand = CardDataManager.Instance?.GetAllCardsCardDateCollectionsInRandomPool() ?? Array.Empty<CardSo>();
                    var randSet = new HashSet<string>(rand.Where(c => c != null).Select(c => c.cardName), StringComparer.Ordinal);

                    var list = all
                        .Where(c => c != null && (string.IsNullOrEmpty(filter) || c.cardName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0))
                        .Take(limit)
                        .Select(c => new
                        {
                            name = c.cardName,
                            localizedName = TryGetLocalized("CardName", c.cardName),
                            rarity = c.CardInfo.rarity.ToString(),
                            colors = (c.CardInfo.cardColorEs ?? Array.Empty<ColorE>()).Select(x => x.ToString()).ToArray(),
                            inRandomPool = randSet.Contains(c.cardName),
                            effectCount = c.CardInfo.cardEffectInfos?.Length ?? 0,
                            hasArt = c.cardArt != null
                        }).ToList();

                    return new
                    {
                        ok = true,
                        cardDataManagerReady = CardDataManager.Instance != null,
                        totalInGame = all.Length,
                        totalInRandomPool = rand.Length,
                        queuedCustomCards = ContentRegistry.Instance.RegisteredCards.Count,
                        matched = list.Count,
                        cards = list
                    };
                }

                case "/inspect/relics":
                {
                    var filter = query.TryGetValue("filter", out var f) ? f : "";
                    var limit = query.TryGetValue("limit", out var l) && int.TryParse(l, out var li) ? Math.Min(li, 200) : 50;
                    var mgr = DataManager.Instance?.GetRelicDataManager();
                    var all = mgr?.GetAllInGameRelicSo() ?? Array.Empty<RelicSo>();

                    var list = all
                        .Where(r => r?.relicInfo != null && (string.IsNullOrEmpty(filter) || r.relicInfo.relicName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0))
                        .Take(limit)
                        .Select(r => new
                        {
                            name = r.relicInfo.relicName,
                            localizedName = TryGetLocalized("Relic", r.relicInfo.relicName),
                            rarity = r.relicInfo.relicRarity.ToString(),
                            mainType = r.relicInfo.relicMainType.ToString(),
                            isSpecial = r.relicInfo.isSpecialRelic,
                            hasIcon = r.relicIcon != null
                        }).ToList();

                    return new
                    {
                        ok = true,
                        relicDataManagerReady = mgr != null,
                        totalInGame = all.Length,
                        queuedCustomRelics = ContentRegistry.Instance.RegisteredRelics.Count,
                        matched = list.Count,
                        relics = list
                    };
                }

                case "/inspect/battle":
                    return BuildBattleSnapshot();

                case "/inspect/ui":
                {
                    var filter = query.TryGetValue("filter", out var f) ? f : "";
                    var buttons = UnityEngine.Object.FindObjectsOfType<Button>(false)
                        .Where(b => b.gameObject.activeInHierarchy)
                        .Select(b => new
                        {
                            name = b.name,
                            text = ConsoleCommands.GetButtonLabel(b),
                            interactable = b.interactable
                        })
                        .Where(b => string.IsNullOrEmpty(filter) ||
                                    b.name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    b.text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                        .Take(80)
                        .ToList();

                    return new { ok = true, scene = SceneManager.GetActiveScene().name, buttons };
                }

                case "/console":
                {
                    var jo = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body);
                    var cmd = jo["command"]?.ToString() ?? "";
                    var lines = ConsoleCommands.Execute(cmd);
                    return new { ok = true, command = cmd, output = lines };
                }

                case "/action/click_ui":
                {
                    var jo = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body);
                    var target = jo["target"]?.ToString() ?? "";
                    var ok = ConsoleCommands.TryClickUiButton(target, out var matched);
                    return new { ok, matched, target };
                }

                case "/logs":
                {
                    var count = query.TryGetValue("count", out var c) && int.TryParse(c, out var ci) ? Math.Min(ci, 500) : 60;
                    var entries = ModLog.GetSnapshot().Reverse().Take(count).Reverse().Select(e => e.ToString()).ToList();
                    return new { ok = true, count = entries.Count, logs = entries };
                }

                default:
                    return new { ok = false, error = $"Unknown endpoint '{path}'" };
            }
        }

        private static T? SafeGet<T>(Func<T?> getter) where T : class
        {
            try { return getter(); }
            catch { return null; }
        }

        private object BuildHealthSnapshot()
        {
            var locale = LocalizationSettings.SelectedLocale?.Identifier.Code ?? "uninitialized";
            var dataMgr = SafeGet(() => DataManager.Instance);
            return new
            {
                ok = true,
                version = ModTheDicePlugin.PluginVersion,
                unityVersion = Application.unityVersion,
                gameVersion = Application.version,
                scene = SceneManager.GetActiveScene().name,
                locale,
                saveIsolated = SaveIsolationPatches.IsSaveIsolated,
                saveFolder = SaveIsolationPatches.ActiveSaveFolder,
                affectsGameplay = ModManager.HasGameplayAffectingMods,
                loadedMods = ModManager.GetLoadedMods().Count,
                totalMods = ModManager.GetAllMods().Count,
                patchCounts = ModTheDicePlugin.PatchCounts,
                managers = new
                {
                    cardDataManager = SafeGet(() => CardDataManager.Instance) != null,
                    dataManager = dataMgr != null,
                    relicDataManager = SafeGet(() => dataMgr?.GetRelicDataManager()) != null,
                    abilityDataManager = SafeGet(() => dataMgr?.GetAbilityDataManager()) != null,
                    battleManager = SafeGet(() => BattleManager.Instance) != null,
                    cardManager = SafeGet(() => CardManager.Instance) != null,
                    relicManager = SafeGet(() => RelicManager.Instance) != null,
                    moneyManager = SafeGet(() => MoneyManager.Instance) != null
                },
                registryCounts = new
                {
                    cards = ContentRegistry.Instance.RegisteredCards.Count,
                    relics = ContentRegistry.Instance.RegisteredRelics.Count,
                    abilities = ContentRegistry.Instance.RegisteredAbilities.Count,
                    customTypes = ModTypeResolver.RegisteredAliasCount
                }
            };
        }

        private object BuildBattleSnapshot()
        {
            var bm = SafeGet(() => BattleManager.Instance);
            var cm = SafeGet(() => CardManager.Instance);
            var rm = SafeGet(() => RelicManager.Instance);
            var em = SafeGet(() => EnemyManager.Instance);
            var mm = SafeGet(() => MoneyManager.Instance);
            var wm = SafeGet(() => WorldManager.Instance);
            var player = SafeGet(() => CharacterPlayer.Instance);
            var manaMgr = SafeGet(() => ManaManager.Instance);

            var campaignState = wm != null ? wm.GetCampaignState().ToString() : "Unknown";
            var inBattle = wm != null && wm.GetCampaignState() == CampaignState.InsideBattle;

            var playerInfo = player != null
                ? new
                {
                    hp = player.GetHealthPoint(),
                    maxHp = player.GetMaxHealthPoint(),
                    block = player.GetSpecialStateNumber("Block"),
                    manaCount = manaMgr?.GetManaArray()?.Length ?? 0
                }
                : null;

            var playerCards = cm != null
                ? cm.GetAllPlayerCards()
                    .Where(c => c != null)
                    .Select(c => new
                    {
                        name = c.CardName,
                        place = c.GetCardPlace().ToString(),
                        rarity = c.rarity.ToString(),
                        rNumbers = c.rollableNumbers?.Where(r => r != null).Select(r => r.GetStableIntNumber()).ToArray() ?? Array.Empty<int>()
                    }).ToList()
                : null;

            var playerRelics = rm != null
                ? rm.GetAllPlayerRelics()
                    .Where(r => r != null)
                    .Select(r => new
                    {
                        name = r.Relic?.GetRelicInfo()?.relicName ?? r.name
                    }).ToList()
                : null;

            var enemies = em != null
                ? em.GetAllEnemy()
                    .Where(e => e != null)
                    .Select(e => new
                    {
                        name = e.name,
                        hp = e.GetHealthPoint(),
                        maxHp = HarmonyLib.Traverse.Create(e).Property("MaxHealthPoint").GetValue<int>(),
                        block = e.GetSpecialStateNumber("Block"),
                        isDead = e.isDead
                    }).ToList()
                : null;

            return new
            {
                ok = true,
                scene = SceneManager.GetActiveScene().name,
                campaignState,
                inBattle,
                turnCount = inBattle && bm != null ? bm.GetTurnCount() : 0,
                gold = mm != null ? mm.GetMoney() : 0,
                player = playerInfo,
                cards = playerCards,
                relics = playerRelics,
                enemies
            };
        }

        private static string TryGetLocalized(string table, string key)
        {
            try
            {
                var ls = new LocalizedString(table, key);
                return ls.GetLocalizedString() ?? "";
            }
            catch
            {
                return "";
            }
        }

        private static ParsedHttpRequest ReadHttpRequest(NetworkStream stream)
        {
            var req = new ParsedHttpRequest();
            using var ms = new MemoryStream();
            var buf = new byte[4096];
            int headerEnd = -1;

            while (headerEnd < 0)
            {
                int read = stream.Read(buf, 0, buf.Length);
                if (read <= 0) break;
                ms.Write(buf, 0, read);
                var data = ms.ToArray();
                headerEnd = FindHeaderEnd(data);
                if (data.Length > MaxHeaderBytes)
                {
                    req.ErrorStatus = 431;
                    req.ErrorMessage = "Request headers exceed maximum size.";
                    return req;
                }
            }

            if (headerEnd < 0) return req;

            var allBytes = ms.ToArray();
            var headerText = Encoding.UTF8.GetString(allBytes, 0, headerEnd);
            var lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return req;

            var reqParts = lines[0].Split(' ');
            if (reqParts.Length < 2)
            {
                req.ErrorStatus = 400;
                req.ErrorMessage = "Malformed HTTP request line.";
                return req;
            }
            req.Method = reqParts[0].Trim();
            var rawTarget = reqParts[1].Trim();

            var path = rawTarget;
            int qIdx = rawTarget.IndexOf('?');
            if (qIdx >= 0)
            {
                path = rawTarget.Substring(0, qIdx);
                var qs = rawTarget.Substring(qIdx + 1);
                foreach (var pair in qs.Split('&'))
                {
                    if (string.IsNullOrEmpty(pair)) continue;
                    var eq = pair.IndexOf('=');
                    if (eq >= 0)
                        req.Query[Uri.UnescapeDataString(pair.Substring(0, eq))] = Uri.UnescapeDataString(pair.Substring(eq + 1));
                    else
                        req.Query[Uri.UnescapeDataString(pair)] = "";
                }
            }
            req.Path = path;

            long contentLength = 0;
            for (int i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                var hName = line.Substring(0, colon).Trim();
                var hVal = line.Substring(colon + 1).Trim();
                req.Headers[hName] = hVal;

                if (string.Equals(hName, "Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    if (!long.TryParse(hVal, out contentLength) || contentLength < 0)
                    {
                        req.ErrorStatus = 400;
                        req.ErrorMessage = "Invalid Content-Length header.";
                        return req;
                    }
                    if (contentLength > MaxBodyBytes)
                    {
                        req.ErrorStatus = 413;
                        req.ErrorMessage = $"Payload too large (max {MaxBodyBytes} bytes).";
                        return req;
                    }
                }
            }

            int bodyStart = headerEnd + 4;
            int alreadyRead = allBytes.Length - bodyStart;
            using var bodyMs = new MemoryStream();
            if (alreadyRead > 0)
            {
                int toCopy = contentLength > 0 ? (int)Math.Min(alreadyRead, contentLength) : Math.Min(alreadyRead, MaxBodyBytes);
                bodyMs.Write(allBytes, bodyStart, toCopy);
            }

            while (contentLength > 0 && bodyMs.Length < contentLength)
            {
                int toRead = (int)Math.Min(buf.Length, contentLength - bodyMs.Length);
                int read = stream.Read(buf, 0, toRead);
                if (read <= 0) break;
                bodyMs.Write(buf, 0, read);
                if (bodyMs.Length > MaxBodyBytes)
                {
                    req.ErrorStatus = 413;
                    req.ErrorMessage = $"Payload too large (max {MaxBodyBytes} bytes).";
                    return req;
                }
            }

            req.Body = Encoding.UTF8.GetString(bodyMs.ToArray());
            return req;
        }

        private static int FindHeaderEnd(byte[] data)
        {
            for (int i = 0; i <= data.Length - 4; i++)
            {
                if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                    return i;
            }
            return -1;
        }

        private static string GetStatusText(int statusCode) => statusCode switch
        {
            200 => "OK",
            400 => "Bad Request",
            401 => "Unauthorized",
            403 => "Forbidden",
            404 => "Not Found",
            405 => "Method Not Allowed",
            413 => "Payload Too Large",
            415 => "Unsupported Media Type",
            431 => "Request Header Fields Too Large",
            504 => "Gateway Timeout",
            _ => "Internal Server Error"
        };

        private static void WriteJsonResponse(NetworkStream stream, int statusCode, object payload)
        {
            var json = JsonConvert.SerializeObject(payload, Formatting.None);
            var bodyBytes = Encoding.UTF8.GetBytes(json);
            var statusText = GetStatusText(statusCode);
            var header = $"HTTP/1.1 {statusCode} {statusText}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
            var headerBytes = Encoding.ASCII.GetBytes(header);
            stream.Write(headerBytes, 0, headerBytes.Length);
            stream.Write(bodyBytes, 0, bodyBytes.Length);
            stream.Flush();
        }
    }
}
