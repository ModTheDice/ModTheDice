using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ModTheDice.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ModTheDice.Modding
{
    public sealed class ModReleasePreview
    {
        public string Owner { get; set; } = "";
        public string Repo { get; set; } = "";
        public string TagName { get; set; } = "";
        public string ReleaseName { get; set; } = "";
        public string ReleaseNotes { get; set; } = "";
        public string AssetName { get; set; } = "";
        public string AssetDownloadUrl { get; set; } = "";
        public long AssetSizeBytes { get; set; }
        public string HtmlUrl { get; set; } = "";
        public bool IsDirectZipUrl { get; set; }
        public bool IsFallbackSourceArchive { get; set; }
    }

    public sealed class ModDownloadResult
    {
        public bool Success { get; set; }
        public string ModId { get; set; } = "";
        public string ModName { get; set; } = "";
        public string Version { get; set; } = "";
        public string Author { get; set; } = "";
        public string InstalledPath { get; set; } = "";
        public bool IsUpdate { get; set; }
        public bool StagedForRestart { get; set; }
        public string Message { get; set; } = "";
        public string? Error { get; set; }
    }

    public sealed class FeaturedModEntry
    {
        public string ModId { get; }
        public string DisplayName { get; }
        public string RepoSlug { get; }
        public string SummaryZh { get; }
        public string SummaryEn { get; }

        public FeaturedModEntry(string modId, string displayName, string repoSlug, string summaryZh, string summaryEn)
        {
            ModId = modId;
            DisplayName = displayName;
            RepoSlug = repoSlug;
            SummaryZh = summaryZh;
            SummaryEn = summaryEn;
        }

        public string RepoUrl => $"https://github.com/{RepoSlug}";
    }

    /// <summary>
    /// Built-in GitHub mod downloader for ModTheDice.
    /// Supports GitHub repository URLs, specific release tag URLs, shorthand "owner/repo",
    /// and direct .zip download URLs. Safely stages live updates to locked Windows DLLs
    /// into Mods/.pending_updates/ and applies them automatically on next game launch.
    /// </summary>
    public static class ModDownloader
    {
        public const string PendingUpdatesDirName = ".pending_updates";

        private static readonly HashSet<string> PendingRestartMods =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static readonly Regex RepoUrlRegex = new Regex(
            @"^https?://(?:www\.)?github\.com/([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+?)(?:\.git)?(?:/releases(?:/tag/([^/?#]+)|/latest)?)?/?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ShorthandRegex = new Regex(
            @"^([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+)(?:@([A-Za-z0-9_.-]+))?$",
            RegexOptions.Compiled);

        private static readonly Regex SafeModIdRegex = new Regex(
            @"^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$",
            RegexOptions.Compiled);

        private static readonly HashSet<string> WindowsReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        private const int MaxZipEntries = 4096;
        private const long MaxZipUncompressedBytes = 512L * 1024 * 1024; // 512 MB

        /// <summary>
        /// Strictly validates a Mod ID so it cannot traverse directories (".", "..", path separators, reserved names).
        /// </summary>
        public static bool IsSafeModId(string? modId)
        {
            if (string.IsNullOrWhiteSpace(modId)) return false;
            var id = modId!.Trim();
            if (id != modId) return false;
            if (id == "." || id == ".." || id.Contains("..") || id.EndsWith(".") || id.StartsWith(".")) return false;
            if (id.IndexOfAny(new[] { '/', '\\', ':' }) >= 0) return false;
            if (!SafeModIdRegex.IsMatch(id)) return false;

            var baseName = id.Split('.')[0];
            if (WindowsReservedNames.Contains(id) || WindowsReservedNames.Contains(baseName)) return false;
            if (string.Equals(id, PendingUpdatesDirName, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        /// <summary>
        /// Resolves a child path under rootDir and guarantees the canonical path stays strictly inside rootDir.
        /// </summary>
        internal static string GetSafeChildPath(string rootDir, string childRelativePath)
        {
            if (string.IsNullOrWhiteSpace(rootDir))
                throw new ArgumentException("Root directory cannot be empty.", nameof(rootDir));
            if (string.IsNullOrWhiteSpace(childRelativePath) || Path.IsPathRooted(childRelativePath))
                throw new InvalidOperationException($"Unsafe relative path '{childRelativePath}'.");

            var fullRoot = Path.GetFullPath(rootDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var fullTarget = Path.GetFullPath(Path.Combine(fullRoot, childRelativePath));

            if (!fullTarget.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) ||
                fullTarget.Length <= fullRoot.Length)
            {
                throw new InvalidOperationException($"Path traversal blocked: '{childRelativePath}' escapes '{rootDir}'.");
            }

            return fullTarget;
        }

        /// <summary>
        /// Extracts a zip archive entry-by-entry while defending against Zip Slip path traversal and archive bombs.
        /// </summary>
        internal static void SafeExtractZip(string zipPath, string extractDir)
        {
            Directory.CreateDirectory(extractDir);
            var fullExtractDir = Path.GetFullPath(extractDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullExtractRootWithSep = fullExtractDir + Path.DirectorySeparatorChar;

            using var archive = ZipFile.OpenRead(zipPath);
            if (archive.Entries.Count > MaxZipEntries)
            {
                throw new InvalidOperationException($"Archive contains too many entries ({archive.Entries.Count} > {MaxZipEntries}).");
            }

            long totalBytes = 0;
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.FullName)) continue;
                if (entry.FullName.IndexOf('\0') >= 0)
                {
                    throw new InvalidOperationException("Zip Slip blocked: archive entry contains null character.");
                }

                var normalizedName = entry.FullName.Replace('\\', '/');
                if (normalizedName.StartsWith("/") || Path.IsPathRooted(normalizedName))
                {
                    throw new InvalidOperationException($"Zip Slip blocked: rooted entry '{entry.FullName}'.");
                }

                var destPath = Path.GetFullPath(Path.Combine(fullExtractDir, normalizedName));
                bool isInside = destPath.StartsWith(fullExtractRootWithSep, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(destPath, fullExtractDir, StringComparison.OrdinalIgnoreCase);
                if (!isInside)
                {
                    throw new InvalidOperationException($"Zip Slip blocked: entry '{entry.FullName}' escapes extraction directory.");
                }

                if (normalizedName.EndsWith("/"))
                {
                    Directory.CreateDirectory(destPath);
                    continue;
                }

                totalBytes += Math.Max(0, entry.Length);
                if (totalBytes > MaxZipUncompressedBytes)
                {
                    throw new InvalidOperationException($"Archive exceeds maximum uncompressed size ({MaxZipUncompressedBytes / (1024 * 1024)} MB).");
                }

                var parentDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }

                entry.ExtractToFile(destPath, overwrite: true);
            }
        }

        public static readonly FeaturedModEntry[] OfficialFeaturedMods =
        {
            new FeaturedModEntry(
                "ModMenu",
                "Storybook Mod Menu",
                "ModTheDice/ModTheDice-ModMenu",
                "原版绘本画风模组管理、配置面板与 GitHub 下载器（主菜单入口 & F8）",
                "Native parchment Mod Manager, MCM config UI & GitHub downloader (Main Menu & F8)"),
            new FeaturedModEntry(
                "SaveSlots",
                "Multi-Save Slots (3 Profiles)",
                "ModTheDice/ModTheDice-SaveSlots",
                "杀戮尖塔风格 3 槽位独立存档切换器、重命名与清空",
                "Slay-the-Spire-style 3 independent save slots & Main Menu switcher"),
            new FeaturedModEntry(
                "ModernConsole",
                "Modern Terminal Console",
                "ModTheDice/ModTheDice-ModernConsole",
                "F9 / ` 现代终端：Tab 补全、历史反向搜索、复制与多语言等宽字体",
                "F9 / ` modern terminal with Tab autocomplete, history search & CJK monospace"),
            new FeaturedModEntry(
                "AchievementControl",
                "Steam Achievement Control",
                "ModTheDice/ModTheDice-AchievementControl",
                "三档 Steam 成就解锁控制：默认 / 永远允许 / 永远阻止",
                "Control Steam achievement unlocking: Default / AlwaysAllow / AlwaysBlock"),
            new FeaturedModEntry(
                "SampleMod",
                "ModTheDice Sample Mod",
                "ModTheDice/ModTheDice-SampleMod",
                "官方开发示例：自定义 1D6 骰子卡牌、遗物、关键词与 JSON 数据包",
                "Official developer example with custom 1D6 card, relic, keyword & JSON pack")
        };

        public static event Action<ModDownloadResult>? OnModInstalled;

        public static IReadOnlyCollection<string> GetPendingRestartModIds()
        {
            lock (PendingRestartMods)
            {
                return PendingRestartMods.ToArray();
            }
        }

        public static bool HasPendingModInstallsOrUpdates()
        {
            lock (PendingRestartMods)
            {
                return PendingRestartMods.Count > 0;
            }
        }

        /// <summary>
        /// Called at the very start of ModManager.Initialize BEFORE any mod DLLs are loaded,
        /// swapping in any staged updates from Mods/.pending_updates/.
        /// </summary>
        internal static void ApplyPendingUpdates(string modsDirectory)
        {
            if (string.IsNullOrWhiteSpace(modsDirectory)) return;
            var pendingRoot = Path.Combine(modsDirectory, PendingUpdatesDirName);
            if (!Directory.Exists(pendingRoot)) return;

            foreach (var stagedDir in Directory.GetDirectories(pendingRoot))
            {
                var modId = Path.GetFileName(stagedDir);
                if (!IsSafeModId(modId))
                {
                    ModLog.Warn($"Skipping unsafe staged mod directory name '{modId}'.");
                    continue;
                }

                string destDir;
                try
                {
                    destDir = GetSafeChildPath(modsDirectory, modId);
                }
                catch (Exception ex)
                {
                    ModLog.Error(ex, $"Blocked unsafe staged update path for '{modId}'");
                    continue;
                }

                try
                {
                    if (Directory.Exists(destDir))
                    {
                        Directory.Delete(destDir, true);
                    }
                    Directory.CreateDirectory(destDir);
                    CopyDirectory(stagedDir, destDir);
                    Directory.Delete(stagedDir, true);
                    ModLog.Info($"Applied staged update for mod '{modId}' -> {destDir}");
                }
                catch (Exception ex)
                {
                    ModLog.Error(ex, $"Failed to apply staged update for mod '{modId}'");
                }
            }

            try
            {
                if (Directory.GetDirectories(pendingRoot).Length == 0 && Directory.GetFiles(pendingRoot).Length == 0)
                {
                    Directory.Delete(pendingRoot, false);
                }
            }
            catch { }
        }

        public static async Task<ModReleasePreview> FetchReleasePreviewAsync(string rawInput, CancellationToken ct = default)
        {
            var input = (rawInput ?? "").Trim();
            if (string.IsNullOrWhiteSpace(input))
                throw new ArgumentException("Please enter a GitHub repository URL, release URL, or owner/repo.");

            // Case 1: Direct .zip download URL (including GitHub release asset URLs)
            if (input.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                input.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                var uri = new Uri(input);
                if (uri.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    var fileName = Path.GetFileName(uri.AbsolutePath);
                    return new ModReleasePreview
                    {
                        AssetName = string.IsNullOrEmpty(fileName) ? "mod.zip" : fileName,
                        AssetDownloadUrl = input,
                        HtmlUrl = input,
                        TagName = "direct-zip",
                        ReleaseName = fileName,
                        IsDirectZipUrl = true
                    };
                }
            }

            // Case 2: GitHub repo / release URL or owner/repo[@tag]
            string owner, repo;
            string? tag = null;

            var repoMatch = RepoUrlRegex.Match(input);
            if (repoMatch.Success)
            {
                owner = repoMatch.Groups[1].Value;
                repo = repoMatch.Groups[2].Value;
                if (repoMatch.Groups[3].Success && !string.IsNullOrWhiteSpace(repoMatch.Groups[3].Value))
                {
                    tag = Uri.UnescapeDataString(repoMatch.Groups[3].Value);
                }
            }
            else
            {
                var shortMatch = ShorthandRegex.Match(input);
                if (!shortMatch.Success)
                {
                    throw new ArgumentException(
                        "Unrecognized GitHub link. Supported formats:\n" +
                        "  • https://github.com/owner/repo\n" +
                        "  • https://github.com/owner/repo/releases/tag/v1.0.0\n" +
                        "  • https://github.com/owner/repo/releases/download/.../mod.zip\n" +
                        "  • owner/repo");
                }
                owner = shortMatch.Groups[1].Value;
                repo = shortMatch.Groups[2].Value;
                if (shortMatch.Groups[3].Success) tag = shortMatch.Groups[3].Value;
            }

            string apiUrl = string.IsNullOrWhiteSpace(tag)
                ? $"https://api.github.com/repos/{owner}/{repo}/releases/latest"
                : $"https://api.github.com/repos/{owner}/{repo}/releases/tags/{Uri.EscapeDataString(tag!)}";

            var (statusCode, body) = await HttpGetStringAsync(apiUrl, ct).ConfigureAwait(false);

            if (statusCode == 404 && string.IsNullOrWhiteSpace(tag))
            {
                // Fallback: maybe repo only has pre-releases or no releases yet -> check /releases list, then default branch zipball
                var (listCode, listBody) = await HttpGetStringAsync($"https://api.github.com/repos/{owner}/{repo}/releases?per_page=1", ct).ConfigureAwait(false);
                if (listCode >= 200 && listCode < 300 && !string.IsNullOrWhiteSpace(listBody))
                {
                    var arr = JArray.Parse(listBody);
                    if (arr.Count > 0 && arr[0] is JObject firstRelease)
                    {
                        return ParseReleaseJson(owner, repo, firstRelease);
                    }
                }

                // Final fallback: source archive zipball (works for data/JSON-only mods!)
                return new ModReleasePreview
                {
                    Owner = owner,
                    Repo = repo,
                    TagName = "HEAD",
                    ReleaseName = $"{owner}/{repo} (source archive)",
                    AssetName = $"{repo}-source.zip",
                    AssetDownloadUrl = $"https://api.github.com/repos/{owner}/{repo}/zipball",
                    HtmlUrl = $"https://github.com/{owner}/{repo}",
                    IsFallbackSourceArchive = true
                };
            }

            if (statusCode < 200 || statusCode >= 300)
            {
                throw new InvalidOperationException($"GitHub API returned HTTP {statusCode}. {Truncate(body, 160)}");
            }

            var obj = JObject.Parse(body);
            return ParseReleaseJson(owner, repo, obj);
        }

        public static async Task<ModDownloadResult> InstallFromGitHubAsync(
            string rawInput,
            Action<string>? onStatus = null,
            Action<float>? onProgress = null,
            CancellationToken ct = default)
        {
            var modsRoot = ModManager.ModsDirectory;
            if (string.IsNullOrWhiteSpace(modsRoot))
            {
                return new ModDownloadResult { Success = false, Error = "ModManager.ModsDirectory is not initialized." };
            }

            var tempRoot = Path.Combine(Path.GetTempPath(), "ModTheDice_DL_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempRoot);

            try
            {
                onStatus?.Invoke("Resolving GitHub release metadata...");
                onProgress?.Invoke(0.05f);

                var preview = await FetchReleasePreviewAsync(rawInput, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(preview.AssetDownloadUrl))
                {
                    throw new InvalidOperationException("No downloadable .zip asset found in this GitHub release.");
                }

                onStatus?.Invoke($"Downloading {preview.AssetName} ({FormatBytes(preview.AssetSizeBytes)})...");
                onProgress?.Invoke(0.12f);

                var zipPath = Path.Combine(tempRoot, "download.zip");
                await DownloadFileAsync(preview.AssetDownloadUrl, zipPath, p =>
                {
                    onProgress?.Invoke(0.12f + p * 0.63f);
                }, ct).ConfigureAwait(false);

                onStatus?.Invoke("Extracting archive & validating mod_manifest.json...");
                onProgress?.Invoke(0.78f);

                var extractDir = Path.Combine(tempRoot, "extracted");
                SafeExtractZip(zipPath, extractDir);

                var manifestPath = FindModManifestPath(extractDir);
                if (manifestPath == null)
                {
                    throw new InvalidOperationException(
                        "Invalid mod package: no 'mod_manifest.json' (or 'mod.json') found inside the downloaded archive.");
                }

                var sourceModDir = Path.GetDirectoryName(manifestPath)!;
                var manifest = JsonConvert.DeserializeObject<ModManifest>(File.ReadAllText(manifestPath));
                if (manifest == null || string.IsNullOrWhiteSpace(manifest.Id))
                {
                    throw new InvalidOperationException("Invalid mod_manifest.json: missing required 'id' field.");
                }

                manifest.Normalize();
                if (!IsSafeModId(manifest.Id))
                {
                    throw new InvalidOperationException($"Unsafe mod id '{manifest.Id}' in mod_manifest.json.");
                }

                // If manifest says has_dll=true, warn if this is a source-only archive without a compiled DLL
                if (manifest.HasDll)
                {
                    var expectedDll = string.IsNullOrWhiteSpace(manifest.EntryDll) ? $"{manifest.Id}.dll" : manifest.EntryDll!;
                    string? expectedDllFullPath = null;
                    try { expectedDllFullPath = GetSafeChildPath(sourceModDir, expectedDll); }
                    catch
                    {
                        throw new InvalidOperationException($"Unsafe entry_dll path '{expectedDll}' in mod_manifest.json.");
                    }

                    var hasAnyDll = File.Exists(expectedDllFullPath) ||
                                    Directory.GetFiles(sourceModDir, "*.dll").Length > 0;
                    if (!hasAnyDll)
                    {
                        throw new InvalidOperationException(
                            $"Mod '{manifest.Name}' declares has_dll=true, but no compiled .dll was found in '{preview.AssetName}'. " +
                            "Please ensure the repository has a compiled Release .zip asset.");
                    }
                }

                onStatus?.Invoke($"Installing '{manifest.Name}' v{manifest.Version}...");
                onProgress?.Invoke(0.88f);

                Directory.CreateDirectory(modsRoot);
                var destDir = GetSafeChildPath(modsRoot, manifest.Id);
                bool existed = Directory.Exists(destDir);
                bool staged = false;

                if (existed && TryReplaceDirectoryInPlace(sourceModDir, destDir))
                {
                    staged = false;
                }
                else if (!existed)
                {
                    Directory.CreateDirectory(destDir);
                    CopyDirectory(sourceModDir, destDir);
                    staged = false;
                }
                else
                {
                    // Existing mod DLL is locked in-memory by Mono -> stage cleanly for next launch!
                    var pendingRoot = Path.Combine(modsRoot, PendingUpdatesDirName);
                    Directory.CreateDirectory(pendingRoot);
                    var stageDir = GetSafeChildPath(pendingRoot, manifest.Id);
                    if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true);
                    Directory.CreateDirectory(stageDir);
                    CopyDirectory(sourceModDir, stageDir);
                    staged = true;
                }

                // Ensure newly installed mod is not disabled in config (marshal to Unity main thread for BepInEx ConfigFile thread safety)
                ModTheDicePlugin.RunOnMainThread(() => ModManager.SetModDisabledInConfig(manifest.Id, false));

                lock (PendingRestartMods)
                {
                    PendingRestartMods.Add(manifest.Id);
                }

                onProgress?.Invoke(1.0f);
                var verb = existed ? (staged ? "Staged update for" : "Updated") : "Installed";
                var msg = $"{verb} '{manifest.Name}' v{manifest.Version} ({manifest.Id}). Restart game to apply.";
                onStatus?.Invoke(msg);
                ModLog.Info($"[ModDownloader] {msg}");

                var result = new ModDownloadResult
                {
                    Success = true,
                    ModId = manifest.Id,
                    ModName = manifest.Name,
                    Version = manifest.Version,
                    Author = manifest.Author,
                    InstalledPath = staged ? Path.Combine(modsRoot, PendingUpdatesDirName, manifest.Id) : destDir,
                    IsUpdate = existed,
                    StagedForRestart = staged,
                    Message = msg
                };

                try { OnModInstalled?.Invoke(result); } catch { }
                return result;
            }
            catch (Exception ex)
            {
                ModLog.Error(ex, $"[ModDownloader] Install failed for '{rawInput}'");
                return new ModDownloadResult
                {
                    Success = false,
                    Error = ex.Message,
                    Message = ex.Message
                };
            }
            finally
            {
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
            }
        }

        private static ModReleasePreview ParseReleaseJson(string owner, string repo, JObject obj)
        {
            string tagName = obj["tag_name"]?.ToString() ?? "";
            string relName = obj["name"]?.ToString() ?? tagName;
            string body = obj["body"]?.ToString() ?? "";
            string htmlUrl = obj["html_url"]?.ToString() ?? $"https://github.com/{owner}/{repo}";
            string zipball = obj["zipball_url"]?.ToString() ?? $"https://api.github.com/repos/{owner}/{repo}/zipball/{tagName}";

            JToken? chosenAsset = null;
            if (obj["assets"] is JArray assets)
            {
                // Prefer .zip asset matching mod package (skip installer .exe or source zips if better match exists)
                chosenAsset = assets.FirstOrDefault(a =>
                {
                    var name = a["name"]?.ToString() ?? "";
                    return name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                           name.IndexOf("Payload", StringComparison.OrdinalIgnoreCase) < 0;
                }) ?? assets.FirstOrDefault(a =>
                {
                    var name = a["name"]?.ToString() ?? "";
                    return name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
                });
            }

            if (chosenAsset != null)
            {
                return new ModReleasePreview
                {
                    Owner = owner,
                    Repo = repo,
                    TagName = tagName,
                    ReleaseName = relName,
                    ReleaseNotes = body,
                    AssetName = chosenAsset["name"]?.ToString() ?? $"{repo}.zip",
                    AssetDownloadUrl = chosenAsset["browser_download_url"]?.ToString() ?? "",
                    AssetSizeBytes = chosenAsset["size"]?.Value<long>() ?? 0,
                    HtmlUrl = htmlUrl,
                    IsFallbackSourceArchive = false
                };
            }

            return new ModReleasePreview
            {
                Owner = owner,
                Repo = repo,
                TagName = tagName,
                ReleaseName = relName,
                ReleaseNotes = body,
                AssetName = $"{repo}-{tagName}.zip",
                AssetDownloadUrl = zipball,
                HtmlUrl = htmlUrl,
                IsFallbackSourceArchive = true
            };
        }

        private static string? FindModManifestPath(string extractDir)
        {
            var direct = Path.Combine(extractDir, "mod_manifest.json");
            if (File.Exists(direct)) return direct;
            var directAlt = Path.Combine(extractDir, "mod.json");
            if (File.Exists(directAlt)) return directAlt;

            // Search up to 3 levels deep (handles <ModId>/mod_manifest.json or repo-tag/<ModId>/mod_manifest.json)
            var found = Directory.GetFiles(extractDir, "mod_manifest.json", SearchOption.AllDirectories)
                .OrderBy(p => p.Length)
                .FirstOrDefault();
            if (found != null) return found;

            return Directory.GetFiles(extractDir, "mod.json", SearchOption.AllDirectories)
                .OrderBy(p => p.Length)
                .FirstOrDefault();
        }

        private static bool TryReplaceDirectoryInPlace(string sourceDir, string destDir)
        {
            try
            {
                // Test if existing DLLs can be overwritten (fails on Windows if Mono currently holds a lock)
                foreach (var dll in Directory.GetFiles(destDir, "*.dll", SearchOption.AllDirectories))
                {
                    using (File.Open(dll, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                }

                Directory.Delete(destDir, true);
                Directory.CreateDirectory(destDir);
                CopyDirectory(sourceDir, destDir);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static HttpClient CreateHttpClient()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch { }

            var proxy = ResolveProxy();
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                UseProxy = proxy != null,
                Proxy = proxy
            };

            var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromMinutes(3)
            };
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ModTheDice", ModTheDicePlugin.PluginVersion));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            return client;
        }

        private static string? ResolveProxyAddress()
        {
            try
            {
                var envProxy = Environment.GetEnvironmentVariable("HTTPS_PROXY")
                               ?? Environment.GetEnvironmentVariable("https_proxy")
                               ?? Environment.GetEnvironmentVariable("HTTP_PROXY")
                               ?? Environment.GetEnvironmentVariable("http_proxy");
                if (!string.IsNullOrWhiteSpace(envProxy))
                {
                    var p = envProxy!.Trim();
                    return p.Contains("://") ? p : "http://" + p;
                }

                // Read Windows Internet Settings proxy (Unity Mono often ignores WinINET proxy by default)
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
                if (key != null)
                {
                    var enabledObj = key.GetValue("ProxyEnable");
                    bool enabled = enabledObj is int i && i != 0;
                    var server = key.GetValue("ProxyServer") as string;
                    if (enabled && !string.IsNullOrWhiteSpace(server))
                    {
                        var addr = server!.Trim();
                        if (addr.Contains("="))
                        {
                            foreach (var part in addr.Split(';'))
                            {
                                var kv = part.Split('=');
                                if (kv.Length == 2 && kv[0].Trim().Equals("https", StringComparison.OrdinalIgnoreCase))
                                {
                                    addr = kv[1].Trim();
                                    break;
                                }
                            }
                            if (addr.Contains("="))
                            {
                                var first = addr.Split(';')[0].Split('=');
                                if (first.Length == 2) addr = first[1].Trim();
                            }
                        }
                        return addr.Contains("://") ? addr : "http://" + addr;
                    }
                }
            }
            catch { }
            return null;
        }

        private static IWebProxy? ResolveProxy()
        {
            var addr = ResolveProxyAddress();
            if (!string.IsNullOrWhiteSpace(addr))
            {
                try { return new WebProxy(addr); } catch { }
            }
            return WebRequest.DefaultWebProxy;
        }

        private static string? FindWindowsCurl()
        {
            try
            {
                var sysCurl = Path.Combine(Environment.SystemDirectory, "curl.exe");
                if (File.Exists(sysCurl)) return sysCurl;
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Validates and canonicalizes an HTTP(S) URL or proxy URI before passing to curl.exe,
        /// rejecting quotes, whitespace, control characters, and non-HTTP(S) schemes to prevent argument injection.
        /// </summary>
        internal static string ValidateSafeUrlForCurl(string rawUrl, bool allowSocksProxy = false)
        {
            if (string.IsNullOrWhiteSpace(rawUrl))
                throw new ArgumentException("URL cannot be empty.");

            var trimmed = rawUrl.Trim();
            foreach (char c in trimmed)
            {
                if (c == '"' || c == '\'' || c == '\r' || c == '\n' || c == '\0' || char.IsWhiteSpace(c) || char.IsControl(c))
                {
                    throw new InvalidOperationException($"Unsafe character detected in URL '{Truncate(trimmed, 80)}'.");
                }
            }

            if (trimmed.StartsWith("-", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"URL must not begin with '-': '{Truncate(trimmed, 80)}'.");
            }

            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            {
                throw new InvalidOperationException($"Invalid absolute URL: '{Truncate(trimmed, 80)}'.");
            }

            var scheme = uri.Scheme.ToLowerInvariant();
            bool schemeOk = scheme == "http" || scheme == "https" ||
                            (allowSocksProxy && (scheme == "socks4" || scheme == "socks4a" || scheme == "socks5" || scheme == "socks5h"));
            if (!schemeOk)
            {
                throw new InvalidOperationException($"Disallowed URL scheme '{uri.Scheme}'. Only HTTP/HTTPS are permitted.");
            }

            var canonical = uri.AbsoluteUri;
            if (canonical.IndexOf('"') >= 0 || canonical.IndexOf('\r') >= 0 || canonical.IndexOf('\n') >= 0 || canonical.IndexOf('\0') >= 0)
            {
                throw new InvalidOperationException("Canonicalized URL contains forbidden characters.");
            }

            return canonical;
        }

        private static string? TryValidateSafeProxy(string? rawProxy)
        {
            if (string.IsNullOrWhiteSpace(rawProxy)) return null;
            try
            {
                return ValidateSafeUrlForCurl(rawProxy!, allowSocksProxy: true);
            }
            catch (Exception ex)
            {
                ModLog.Warn($"Ignoring unsafe proxy setting: {ex.Message}");
                return null;
            }
        }

        private static async Task<(int statusCode, string body)> HttpGetStringAsync(string url, CancellationToken ct)
        {
            var safeUrl = ValidateSafeUrlForCurl(url, allowSocksProxy: false);

            // Prefer native Windows curl.exe (Schannel TLS 1.3 + clean proxy support) over Unity Mono's older btls HttpClient
            var curlPath = FindWindowsCurl();
            if (curlPath != null)
            {
                var safeProxy = TryValidateSafeProxy(ResolveProxyAddress());
                var proxyArg = !string.IsNullOrWhiteSpace(safeProxy) ? $"--proxy \"{safeProxy}\" " : "";
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = curlPath,
                    Arguments = $"{proxyArg}-sSL --retry 2 --connect-timeout 15 --max-time 45 -H \"User-Agent: ModTheDice/{ModTheDicePlugin.PluginVersion}\" -H \"Accept: application/vnd.github+json\" -w \"\\n__HTTP_CODE__:%{{http_code}}\" -- \"{safeUrl}\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8
                };

                using var proc = System.Diagnostics.Process.Start(psi)
                                 ?? throw new InvalidOperationException("Failed to start curl.exe");
                var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                var stderrTask = proc.StandardError.ReadToEndAsync();
                await Task.Run(() => proc.WaitForExit(), ct).ConfigureAwait(false);
                var stdout = await stdoutTask.ConfigureAwait(false);
                var stderr = await stderrTask.ConfigureAwait(false);

                const string marker = "__HTTP_CODE__:";
                int idx = stdout.LastIndexOf(marker, StringComparison.Ordinal);
                if (idx >= 0)
                {
                    var codeStr = stdout.Substring(idx + marker.Length).Trim();
                    var body = stdout.Substring(0, idx).TrimEnd();
                    if (int.TryParse(codeStr, out int code) && code > 0)
                    {
                        return (code, body);
                    }
                }

                throw new InvalidOperationException($"curl request failed (exit={proc.ExitCode}): {Truncate(stderr, 200)}");
            }

            using var client = CreateHttpClient();
            using var resp = await client.GetAsync(safeUrl, ct).ConfigureAwait(false);
            var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            return ((int)resp.StatusCode, text);
        }

        private static async Task DownloadFileAsync(string url, string destPath, Action<float>? onProgress, CancellationToken ct)
        {
            var safeUrl = ValidateSafeUrlForCurl(url, allowSocksProxy: false);
            if (string.IsNullOrWhiteSpace(destPath) || destPath.IndexOf('"') >= 0 || destPath.IndexOf('\0') >= 0)
            {
                throw new InvalidOperationException("Unsafe destination path for download.");
            }

            var curlPath = FindWindowsCurl();
            if (curlPath != null)
            {
                onProgress?.Invoke(0.15f);
                var safeProxy = TryValidateSafeProxy(ResolveProxyAddress());
                var proxyArg = !string.IsNullOrWhiteSpace(safeProxy) ? $"--proxy \"{safeProxy}\" " : "";
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = curlPath,
                    Arguments = $"{proxyArg}-fsSL --retry 2 --connect-timeout 15 --max-time 180 -H \"User-Agent: ModTheDice/{ModTheDicePlugin.PluginVersion}\" -o \"{destPath}\" -- \"{safeUrl}\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var proc = System.Diagnostics.Process.Start(psi)
                                 ?? throw new InvalidOperationException("Failed to start curl.exe");
                var stderrTask = proc.StandardError.ReadToEndAsync();
                await Task.Run(() => proc.WaitForExit(), ct).ConfigureAwait(false);
                var stderr = await stderrTask.ConfigureAwait(false);
                if (proc.ExitCode != 0 || !File.Exists(destPath))
                {
                    throw new InvalidOperationException($"Download failed (curl exit={proc.ExitCode}): {Truncate(stderr, 200)}");
                }
                onProgress?.Invoke(1f);
                return;
            }

            using var client = CreateHttpClient();
            using var resp = await client.GetAsync(safeUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            var total = resp.Content.Headers.ContentLength ?? -1L;
            using var input = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var output = File.Create(destPath);

            var buffer = new byte[65536];
            long received = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
                received += read;
                if (total > 0)
                {
                    onProgress?.Invoke(Math.Min(1f, (float)received / total));
                }
            }
            onProgress?.Invoke(1f);
        }

        private static void CopyDirectory(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (var file in Directory.GetFiles(sourceDir))
            {
                File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), true);
            }
            foreach (var sub in Directory.GetDirectories(sourceDir))
            {
                CopyDirectory(sub, Path.Combine(destDir, Path.GetFileName(sub)));
            }
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes <= 0) return "unknown size";
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
            return $"{bytes / (1024.0 * 1024.0):0.00} MB";
        }

        private static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= max ? s : s.Substring(0, max) + "...";
        }
    }
}
