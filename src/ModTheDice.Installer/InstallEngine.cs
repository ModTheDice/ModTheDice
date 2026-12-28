using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ModTheDice.Installer;

public sealed class BundledModDescriptor
{
    public string Id { get; init; } = "";
    public string GitHubRepo { get; init; } = "";
    public string DisplayNameZh { get; init; } = "";
    public string DisplayNameEn { get; init; } = "";
    public string DescriptionZh { get; init; } = "";
    public string DescriptionEn { get; init; } = "";
    public bool DefaultSelected { get; init; } = true;
}

public sealed class InstallOptions
{
    public string GameDir { get; init; } = "";
    public bool InstallBepInEx { get; init; } = true;
    public bool ForceReinstallBepInEx { get; init; } = false;
    public HashSet<string> SelectedMods { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public string? LocalPayloadZip { get; init; }
    public string GitHubRepo { get; init; } = "ModTheDice/ModTheDice";
    public string ReleaseTag { get; init; } = "latest";
}

/// <summary>
/// Core installation, update, and clean-uninstall engine modeled after Celeste's Everest / Olympus.
/// Supports local payload zips, local developer build outputs, and automatic GitHub Releases fetching.
/// </summary>
public static class InstallEngine
{
    public const string BepInExVersion = "5.4.23.5";
    public const string BepInExDownloadUrl =
        "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.5/BepInEx_win_x64_5.4.23.5.zip";

    public static readonly BundledModDescriptor[] OfficialMods =
    {
        new()
        {
            Id = "ModMenu",
            GitHubRepo = "ModTheDice/ModTheDice-ModMenu",
            DisplayNameZh = "ModMenu — 模组工坊菜单 + GitHub 下载器",
            DisplayNameEn = "ModMenu — Storybook Mod Menu + GitHub Downloader",
            DescriptionZh = "在主菜单添加原版画风“模组”入口，提供开关/配置面板与 GitHub 链接安装模组（F8）",
            DescriptionEn = "Native Main Menu 'Mods' button + parchment manager, MCM config & GitHub downloader (F8)",
            DefaultSelected = true
        },
        new()
        {
            Id = "SaveSlots",
            GitHubRepo = "ModTheDice/ModTheDice-SaveSlots",
            DisplayNameZh = "SaveSlots — 三槽位存档切换",
            DisplayNameEn = "SaveSlots — 3 Save Profiles",
            DescriptionZh = "仿照《杀戮尖塔》在主菜单提供 3 个独立存档槽位切换、重命名与清空",
            DescriptionEn = "Slay-the-Spire-style 3 independent save slots & Main Menu profile switcher",
            DefaultSelected = true
        },
        new()
        {
            Id = "ModernConsole",
            GitHubRepo = "ModTheDice/ModTheDice-ModernConsole",
            DisplayNameZh = "ModernConsole — 现代终端控制台",
            DisplayNameEn = "ModernConsole — Modern Terminal",
            DescriptionZh = "F9 / ` 呼出，支持 Tab 命令补全、历史搜索、复制与多语言等宽字体",
            DescriptionEn = "F9 / ` terminal with Tab autocomplete, history search, copyable output & CJK monospace",
            DefaultSelected = true
        },
        new()
        {
            Id = "AchievementControl",
            GitHubRepo = "ModTheDice/ModTheDice-AchievementControl",
            DisplayNameZh = "AchievementControl — Steam 成就开关",
            DisplayNameEn = "AchievementControl — Steam Achievements",
            DescriptionZh = "自由选择 Steam 成就策略：默认 / 永远允许 / 永远阻止",
            DescriptionEn = "Control Steam achievement unlocking: Default / AlwaysAllow / AlwaysBlock",
            DefaultSelected = true
        },
        new()
        {
            Id = "SampleMod",
            GitHubRepo = "ModTheDice/ModTheDice-SampleMod",
            DisplayNameZh = "SampleMod — 示例模组（含自定义卡牌/遗物）",
            DisplayNameEn = "SampleMod — Example Mod (Cards/Relics)",
            DescriptionZh = "官方示例模组，开启后会启用模组隔离存档，仅推荐开发者或尝鲜勾选",
            DescriptionEn = "Reference mod with custom card/relic (enables modded save isolation)",
            DefaultSelected = false
        }
    };

    private const int MaxZipEntries = 4096;
    private const long MaxZipUncompressedBytes = 512L * 1024 * 1024;

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ModTheDice-Installer", "0.2.2"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        var ghToken = Environment.GetEnvironmentVariable("GITHUB_TOKEN") ?? Environment.GetEnvironmentVariable("GH_TOKEN");
        if (!string.IsNullOrWhiteSpace(ghToken))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ghToken.Trim());
        }
        return client;
    }

    private static void SafeExtractZip(string zipPath, string extractDir)
    {
        Directory.CreateDirectory(extractDir);
        var fullRoot = Path.GetFullPath(extractDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullRootWithSep = fullRoot + Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > MaxZipEntries)
        {
            throw new InvalidOperationException($"Archive contains too many entries ({archive.Entries.Count} > {MaxZipEntries}).");
        }

        long totalBytes = 0;
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.FullName)) continue;
            if (entry.FullName.Contains('\0'))
            {
                throw new InvalidOperationException("Zip Slip blocked: archive entry contains null character.");
            }

            var normalized = entry.FullName.Replace('\\', '/');
            if (normalized.StartsWith('/') || Path.IsPathRooted(normalized))
            {
                throw new InvalidOperationException($"Zip Slip blocked: rooted entry '{entry.FullName}'.");
            }

            var destPath = Path.GetFullPath(Path.Combine(fullRoot, normalized));
            if (!destPath.StartsWith(fullRootWithSep, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(destPath, fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Zip Slip blocked: entry '{entry.FullName}' escapes target directory.");
            }

            if (normalized.EndsWith('/'))
            {
                Directory.CreateDirectory(destPath);
                continue;
            }

            totalBytes += Math.Max(0, entry.Length);
            if (totalBytes > MaxZipUncompressedBytes)
            {
                throw new InvalidOperationException("Archive exceeds maximum uncompressed size limit (512 MB).");
            }

            var parent = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            entry.ExtractToFile(destPath, overwrite: true);
        }
    }

    private static async Task<string> FetchGitHubReleaseJsonAsync(
        HttpClient http,
        string repoSlug,
        string releaseTag,
        Action<string> log,
        CancellationToken ct)
    {
        bool isLatest = string.Equals(releaseTag, "latest", StringComparison.OrdinalIgnoreCase);
        string primaryUrl = isLatest
            ? $"https://api.github.com/repos/{repoSlug}/releases/latest"
            : $"https://api.github.com/repos/{repoSlug}/releases/tags/{Uri.EscapeDataString(releaseTag)}";

        using var resp = await http.GetAsync(primaryUrl, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.Forbidden ||
            (int)resp.StatusCode == 429)
        {
            ThrowIfRateLimited(resp, repoSlug);
        }

        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound && isLatest)
        {
            // Fallback for repositories that only publish pre-releases
            log($"No stable 'latest' release for {repoSlug}; checking pre-releases...");
            using var listResp = await http.GetAsync($"https://api.github.com/repos/{repoSlug}/releases?per_page=1", ct);
            if (listResp.StatusCode == System.Net.HttpStatusCode.Forbidden || (int)listResp.StatusCode == 429)
            {
                ThrowIfRateLimited(listResp, repoSlug);
            }
            listResp.EnsureSuccessStatusCode();
            var listJson = await listResp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(listJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
            {
                return doc.RootElement[0].GetRawText();
            }
            throw new InvalidOperationException($"No releases (including pre-releases) found for GitHub repo '{repoSlug}'.");
        }

        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }

    private static void ThrowIfRateLimited(HttpResponseMessage resp, string repoSlug)
    {
        if (resp.Headers.TryGetValues("X-RateLimit-Remaining", out var remVals) &&
            remVals.Any(v => v.Trim() == "0"))
        {
            string resetInfo = "";
            if (resp.Headers.TryGetValues("X-RateLimit-Reset", out var resetVals) &&
                long.TryParse(resetVals.FirstOrDefault(), out var epoch))
            {
                var resetLocal = DateTimeOffset.FromUnixTimeSeconds(epoch).ToLocalTime();
                resetInfo = $" Resets at {resetLocal:HH:mm:ss}.";
            }
            throw new InvalidOperationException(
                $"GitHub API rate limit exceeded while fetching '{repoSlug}' (unauthenticated limit is 60 requests/hour).{resetInfo} " +
                "Please wait and retry, or set the GITHUB_TOKEN environment variable.");
        }
    }

    private static void ReplaceDirectoryClean(string sourceDir, string destDir)
    {
        if (Directory.Exists(destDir))
        {
            Directory.Delete(destDir, recursive: true);
        }
        Directory.CreateDirectory(destDir);
        CopyDirectory(sourceDir, destDir);
    }

    public static async Task InstallAsync(
        InstallOptions opts,
        Action<string> log,
        Action<int> progress,
        CancellationToken ct = default)
    {
        var inspection = GamePathDetector.InspectDirectory(opts.GameDir);
        if (!inspection.IsValid)
        {
            throw new InvalidOperationException($"Invalid DICEOMANCER directory: '{opts.GameDir}' (Diceomancer.exe not found).");
        }

        if (Process.GetProcessesByName("Diceomancer").Length > 0)
        {
            throw new InvalidOperationException("DICEOMANCER is currently running. Please close the game before installing or updating.");
        }

        progress(5);
        log($"Target DICEOMANCER directory: {opts.GameDir}");

        // 1. Install BepInEx 5.4.23.5 (x64 Mono) if missing or forced
        if (opts.InstallBepInEx && (!inspection.HasBepInEx || opts.ForceReinstallBepInEx))
        {
            await EnsureBepInExAsync(opts.GameDir, log, p => progress(5 + (int)(p * 0.40)), ct);
        }
        else
        {
            log("BepInEx 5.x already detected — keeping existing BepInEx installation.");
            progress(45);
        }

        // 2. Locate or download ModTheDice payload (Core + official mods)
        var tempWork = Path.Combine(Path.GetTempPath(), "ModTheDice_Installer_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempWork);

        try
        {
            string payloadRoot = await AcquirePayloadRootAsync(opts, tempWork, log, p => progress(45 + (int)(p * 0.35)), ct);

            // 3. Deploy ModTheDice.Core
            progress(82);
            DeployCore(payloadRoot, opts.GameDir, log);

            // 4. Deploy selected official mods (from local payload OR directly from each standalone mod's GitHub Release!)
            progress(85);
            var modsDestRoot = Path.Combine(opts.GameDir, "Mods");
            Directory.CreateDirectory(modsDestRoot);

            int modIdx = 0;
            int modTotal = Math.Max(1, opts.SelectedMods.Count);
            foreach (var modId in opts.SelectedMods)
            {
                await DeployOrDownloadModAsync(payloadRoot, modsDestRoot, modId, tempWork, log, ct);
                modIdx++;
                progress(85 + (int)(11.0 * modIdx / modTotal));
            }

            // 5. Verify installation
            progress(96);
            var after = GamePathDetector.InspectDirectory(opts.GameDir);
            if (!after.HasBepInEx || !after.HasModTheDiceCore)
            {
                throw new InvalidOperationException("Installation verification failed: BepInEx or ModTheDice.Core.dll missing after deployment.");
            }

            progress(100);
            log($"Installation complete! ModTheDice Core + {opts.SelectedMods.Count} mod(s) ready.");
        }
        finally
        {
            try { if (Directory.Exists(tempWork)) Directory.Delete(tempWork, true); } catch { }
        }
    }

    public static void Uninstall(string gameDir, bool removeBepInEx, Action<string> log)
    {
        if (Process.GetProcessesByName("Diceomancer").Length > 0)
        {
            throw new InvalidOperationException("DICEOMANCER is currently running. Please close the game before uninstalling.");
        }

        var corePluginDir = Path.Combine(gameDir, "BepInEx", "plugins", "ModTheDice");
        if (Directory.Exists(corePluginDir))
        {
            Directory.Delete(corePluginDir, true);
            log($"Removed {corePluginDir}");
        }
        else
        {
            log("ModTheDice.Core plugin directory was not present.");
        }

        if (removeBepInEx)
        {
            string[] files = { "winhttp.dll", "doorstop_config.ini", ".doorstop_version", "changelog.txt" };
            foreach (var f in files)
            {
                var p = Path.Combine(gameDir, f);
                if (File.Exists(p))
                {
                    File.Delete(p);
                    log($"Removed {p}");
                }
            }

            var bepCore = Path.Combine(gameDir, "BepInEx", "core");
            if (Directory.Exists(bepCore))
            {
                Directory.Delete(bepCore, true);
                log($"Removed {bepCore}");
            }
        }

        log("Uninstall finished. Your Mods/ folder and all player save files were preserved.");
    }

    private static async Task EnsureBepInExAsync(string gameDir, Action<string> log, Action<int> progress, CancellationToken ct)
    {
        // Check local cache beside installer first (offline friendly!)
        var exeDir = AppContext.BaseDirectory;
        var localBepZip = Path.Combine(exeDir, "payload", $"BepInEx_win_x64_{BepInExVersion}.zip");
        var localBepFolder = FindLocalBepInExCache(exeDir);

        if (localBepFolder != null)
        {
            log($"Copying BepInEx {BepInExVersion} from local cache: {localBepFolder}");
            CopyDirectory(localBepFolder, gameDir);
            progress(100);
            return;
        }

        string zipPath = localBepZip;
        bool deleteZipAfter = false;

        if (!File.Exists(zipPath))
        {
            zipPath = Path.Combine(Path.GetTempPath(), $"BepInEx_win_x64_{BepInExVersion}.zip");
            deleteZipAfter = true;
            log($"Downloading BepInEx {BepInExVersion} (x64 Mono) from GitHub...");
            await DownloadFileAsync(BepInExDownloadUrl, zipPath, p => progress((int)(p * 0.75)), ct);
        }
        else
        {
            log($"Using bundled BepInEx archive: {zipPath}");
            progress(75);
        }

        log("Extracting BepInEx into DICEOMANCER directory...");
        SafeExtractZip(zipPath, gameDir);
        progress(100);

        if (deleteZipAfter)
        {
            try { File.Delete(zipPath); } catch { }
        }
    }

    private static async Task<string> AcquirePayloadRootAsync(
        InstallOptions opts,
        string tempWork,
        Action<string> log,
        Action<int> progress,
        CancellationToken ct)
    {
        // Priority 1: Explicit --payload-zip
        if (!string.IsNullOrWhiteSpace(opts.LocalPayloadZip) && File.Exists(opts.LocalPayloadZip))
        {
            log($"Extracting local payload zip: {opts.LocalPayloadZip}");
            var extractDir = Path.Combine(tempWork, "payload");
            SafeExtractZip(opts.LocalPayloadZip, extractDir);
            progress(100);
            return extractDir;
        }

        // Priority 2: Bundled payload/ folder or payload zip next to the installer .exe
        var exeDir = AppContext.BaseDirectory;
        var adjacentPayloadDir = Path.Combine(exeDir, "payload");
        if (File.Exists(Path.Combine(adjacentPayloadDir, "BepInEx", "plugins", "ModTheDice", "ModTheDice.Core.dll")))
        {
            log($"Using bundled payload folder: {adjacentPayloadDir}");
            progress(100);
            return adjacentPayloadDir;
        }

        var adjacentZip = Path.Combine(exeDir, "ModTheDice-Payload.zip");
        if (File.Exists(adjacentZip))
        {
            log($"Extracting bundled payload archive: {adjacentZip}");
            var extractDir = Path.Combine(tempWork, "payload");
            SafeExtractZip(adjacentZip, extractDir);
            progress(100);
            return extractDir;
        }

        // Priority 3: Local repo build outputs (when developer runs installer from repo)
        var repoRoot = FindLocalRepoRoot(exeDir);
        if (repoRoot != null)
        {
            var staged = StageFromLocalRepo(repoRoot, Path.Combine(tempWork, "staged"), log);
            if (staged != null)
            {
                progress(100);
                return staged;
            }
        }

        // Priority 4: Download latest ModTheDice-Payload.zip from GitHub Releases (Everest/Olympus style!)
        log($"Fetching release metadata from GitHub ({opts.GitHubRepo} @ {opts.ReleaseTag})...");
        using var http = CreateHttpClient();
        var json = await FetchGitHubReleaseJsonAsync(http, opts.GitHubRepo, opts.ReleaseTag, log, ct);

        string? assetUrl = null;
        string? tagName = null;
        using (var doc = JsonDocument.Parse(json))
        {
            if (doc.RootElement.TryGetProperty("tag_name", out var tagEl))
                tagName = tagEl.GetString();

            if (doc.RootElement.TryGetProperty("assets", out var assets))
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.GetProperty("name").GetString() ?? "";
                    if (name.Contains("Payload", StringComparison.OrdinalIgnoreCase) &&
                        name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        assetUrl = asset.GetProperty("browser_download_url").GetString();
                        break;
                    }
                }
            }
        }

        if (string.IsNullOrWhiteSpace(assetUrl))
        {
            throw new InvalidOperationException(
                $"No ModTheDice-Payload.zip asset found in GitHub release '{tagName ?? opts.ReleaseTag}'.");
        }

        var dlZip = Path.Combine(tempWork, "ModTheDice-Payload.zip");
        log($"Downloading ModTheDice {tagName ?? opts.ReleaseTag} payload...");
        await DownloadFileAsync(assetUrl, dlZip, p => progress((int)(p * 0.85)), ct);

        var outDir = Path.Combine(tempWork, "payload");
        SafeExtractZip(dlZip, outDir);
        progress(100);
        return outDir;
    }

    private static void DeployCore(string payloadRoot, string gameDir, Action<string> log)
    {
        var srcCore = Path.Combine(payloadRoot, "BepInEx", "plugins", "ModTheDice", "ModTheDice.Core.dll");
        if (!File.Exists(srcCore))
        {
            srcCore = Path.Combine(payloadRoot, "ModTheDice.Core.dll");
        }
        if (!File.Exists(srcCore))
        {
            throw new FileNotFoundException("ModTheDice.Core.dll not found inside payload.", srcCore);
        }

        var destDir = Path.Combine(gameDir, "BepInEx", "plugins", "ModTheDice");
        Directory.CreateDirectory(destDir);
        File.Copy(srcCore, Path.Combine(destDir, "ModTheDice.Core.dll"), overwrite: true);
        log($"Installed ModTheDice.Core.dll -> {destDir}");
    }

    private static async Task DeployOrDownloadModAsync(
        string payloadRoot,
        string modsDestRoot,
        string modId,
        string tempWork,
        Action<string> log,
        CancellationToken ct)
    {
        var srcModDir = Path.Combine(payloadRoot, "Mods", modId);
        if (Directory.Exists(srcModDir))
        {
            var destModDir = Path.Combine(modsDestRoot, modId);
            ReplaceDirectoryClean(srcModDir, destModDir);
            log($"Installed mod '{modId}' from payload -> {destModDir}");
            return;
        }

        // Download directly from the standalone official mod's GitHub Release (Olympus/Everest style!)
        var desc = OfficialMods.FirstOrDefault(m => m.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        if (desc == null || string.IsNullOrWhiteSpace(desc.GitHubRepo))
        {
            log($"[Warn] Unknown mod '{modId}' not in payload and no standalone repo mapped; skipped.");
            return;
        }

        log($"Downloading standalone mod '{modId}' from GitHub ({desc.GitHubRepo})...");
        using var http = CreateHttpClient();
        var releaseJson = await FetchGitHubReleaseJsonAsync(http, desc.GitHubRepo, "latest", log, ct);

        string? assetUrl = null;
        string? assetName = null;
        using (var doc = JsonDocument.Parse(releaseJson))
        {
            if (doc.RootElement.TryGetProperty("assets", out var assets))
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.GetProperty("name").GetString() ?? "";
                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        assetName = name;
                        assetUrl = a.GetProperty("browser_download_url").GetString();
                        break;
                    }
                }
            }
        }

        if (string.IsNullOrWhiteSpace(assetUrl))
        {
            log($"[Warn] No .zip release asset found for {desc.GitHubRepo}; skipped.");
            return;
        }

        var zipPath = Path.Combine(tempWork, $"{modId}.zip");
        var extractDir = Path.Combine(tempWork, $"extract_{modId}");
        await DownloadFileAsync(assetUrl, zipPath, _ => { }, ct);
        SafeExtractZip(zipPath, extractDir);

        var manifest = Directory.GetFiles(extractDir, "mod_manifest.json", SearchOption.AllDirectories)
            .OrderBy(p => p.Length)
            .FirstOrDefault();
        if (manifest == null)
        {
            log($"[Warn] Archive '{assetName}' for '{modId}' did not contain mod_manifest.json; skipped.");
            return;
        }

        var modSource = Path.GetDirectoryName(manifest)!;
        var destDir = Path.Combine(modsDestRoot, modId);
        ReplaceDirectoryClean(modSource, destDir);
        log($"Installed mod '{modId}' ({assetName}) -> {destDir}");
    }

    private static string? StageFromLocalRepo(string repoRoot, string stageDir, Action<string> log)
    {
        var coreDll = Path.Combine(repoRoot, "src", "ModTheDice.Core", "bin", "Release", "ModTheDice.Core.dll");
        if (!File.Exists(coreDll)) return null;

        log($"Using local repository Release builds from: {repoRoot}");
        var coreDest = Path.Combine(stageDir, "BepInEx", "plugins", "ModTheDice");
        Directory.CreateDirectory(coreDest);
        File.Copy(coreDll, Path.Combine(coreDest, "ModTheDice.Core.dll"), true);

        var modMap = new (string Id, string ProjFolder, string DllName)[]
        {
            ("ModMenu", "ModTheDice.ModMenu", "ModMenu.dll"),
            ("SaveSlots", "ModTheDice.SaveSlots", "SaveSlots.dll"),
            ("ModernConsole", "ModTheDice.ModernConsole", "ModernConsole.dll"),
            ("AchievementControl", "ModTheDice.AchievementControl", "AchievementControl.dll"),
            ("SampleMod", "ModTheDice.SampleMod", "SampleMod.dll")
        };

        foreach (var (id, folder, dll) in modMap)
        {
            var projDir = Path.Combine(repoRoot, "src", folder);
            var dllPath = Path.Combine(projDir, "bin", "Release", dll);
            var manifestPath = Path.Combine(projDir, "mod_manifest.json");
            if (!File.Exists(dllPath) || !File.Exists(manifestPath)) continue;

            var modDest = Path.Combine(stageDir, "Mods", id);
            Directory.CreateDirectory(modDest);
            File.Copy(dllPath, Path.Combine(modDest, dll), true);
            File.Copy(manifestPath, Path.Combine(modDest, "mod_manifest.json"), true);

            foreach (var sub in new[] { "content", "assets", "localization" })
            {
                var subSrc = Path.Combine(projDir, sub);
                if (Directory.Exists(subSrc))
                {
                    CopyDirectory(subSrc, Path.Combine(modDest, sub));
                }
            }
        }

        return stageDir;
    }

    private static string? FindLocalRepoRoot(string startDir)
    {
        var dir = new DirectoryInfo(startDir);
        for (int i = 0; i < 6 && dir != null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ModTheDice.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }

    private static string? FindLocalBepInExCache(string startDir)
    {
        var repo = FindLocalRepoRoot(startDir);
        if (repo != null)
        {
            var cached = Path.Combine(repo, "libs", "BepInEx");
            if (File.Exists(Path.Combine(cached, "winhttp.dll")))
                return cached;
        }
        return null;
    }

    private static async Task DownloadFileAsync(string url, string destPath, Action<int> progress, CancellationToken ct)
    {
        using var http = CreateHttpClient();
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        long total = resp.Content.Headers.ContentLength ?? -1;
        await using var input = await resp.Content.ReadAsStreamAsync(ct);
        await using var output = File.Create(destPath);

        var buffer = new byte[81920];
        long readTotal = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            readTotal += read;
            if (total > 0)
            {
                progress((int)Math.Clamp(readTotal * 100 / total, 0, 100));
            }
        }
        progress(100);
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var sub in Directory.GetDirectories(sourceDir))
        {
            CopyDirectory(sub, Path.Combine(destDir, Path.GetFileName(sub)));
        }
    }
}
