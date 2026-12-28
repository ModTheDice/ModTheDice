using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ModTheDice.Installer;

public sealed class DetectedGameInstall
{
    public string GameDir { get; init; } = "";
    public bool IsValid { get; init; }
    public bool HasBepInEx { get; init; }
    public bool HasModTheDiceCore { get; init; }
    public string? InstalledCoreVersion { get; init; }
    public List<string> InstalledMods { get; init; } = new();
    public string DetectionSource { get; init; } = "";
}

/// <summary>
/// Olympus / Everest-inspired auto-detector for DICEOMANCER Steam installations:
/// scans Windows Steam registry keys, parses steamapps/libraryfolders.vdf across all drives,
/// and falls back to common Steam library locations.
/// </summary>
public static class GamePathDetector
{
    public const string SteamAppId = "2501600";
    private const string GameFolderName = "DICEOMANCER";

    public static List<DetectedGameInstall> DetectAll()
    {
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string path, string source)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var full = Path.GetFullPath(path.Trim().Trim('"'));
                if (candidates.Add(full))
                {
                    sources[full] = source;
                }
            }
            catch { }
        }

        // 1. Discover Steam root folders from Windows Registry
        var steamRoots = FindSteamRoots();
        foreach (var steamRoot in steamRoots)
        {
            AddCandidate(Path.Combine(steamRoot, "steamapps", "common", GameFolderName), "Steam Registry");

            // Parse libraryfolders.vdf for secondary Steam libraries on other drives
            var vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            foreach (var libPath in ParseLibraryFoldersVdf(vdfPath))
            {
                AddCandidate(Path.Combine(libPath, "steamapps", "common", GameFolderName), "Steam libraryfolders.vdf");
            }
        }

        // 2. Common fallback paths across fixed drives
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var root = drive.RootDirectory.FullName;
            AddCandidate(Path.Combine(root, "Program Files (x86)", "Steam", "steamapps", "common", GameFolderName), "Common Path");
            AddCandidate(Path.Combine(root, "Program Files", "Steam", "steamapps", "common", GameFolderName), "Common Path");
            AddCandidate(Path.Combine(root, "SteamLibrary", "steamapps", "common", GameFolderName), "Common Path");
            AddCandidate(Path.Combine(root, "Games", "SteamLibrary", "steamapps", "common", GameFolderName), "Common Path");
            AddCandidate(Path.Combine(root, "Steam", "steamapps", "common", GameFolderName), "Common Path");
        }

        var validInstalls = new List<DetectedGameInstall>();
        foreach (var dir in candidates)
        {
            var info = InspectDirectory(dir, sources.TryGetValue(dir, out var src) ? src : "Manual");
            if (info.IsValid)
            {
                validInstalls.Add(info);
            }
        }

        return validInstalls;
    }

    public static DetectedGameInstall InspectDirectory(string dir, string source = "Manual")
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            return new DetectedGameInstall { GameDir = dir ?? "", IsValid = false, DetectionSource = source };
        }

        var exePath = Path.Combine(dir, "Diceomancer.exe");
        var managedAsm = Path.Combine(dir, "Diceomancer_Data", "Managed", "Assembly-CSharp.dll");
        bool valid = File.Exists(exePath) && File.Exists(managedAsm);

        bool hasBepInEx = File.Exists(Path.Combine(dir, "winhttp.dll")) &&
                          File.Exists(Path.Combine(dir, "BepInEx", "core", "BepInEx.dll"));

        var coreDll = Path.Combine(dir, "BepInEx", "plugins", "ModTheDice", "ModTheDice.Core.dll");
        bool hasCore = File.Exists(coreDll);
        string? coreVer = null;
        if (hasCore)
        {
            try
            {
                var fvi = System.Diagnostics.FileVersionInfo.GetVersionInfo(coreDll);
                coreVer = !string.IsNullOrWhiteSpace(fvi.ProductVersion) ? fvi.ProductVersion : fvi.FileVersion;
            }
            catch { coreVer = "installed"; }
        }

        var mods = new List<string>();
        var modsDir = Path.Combine(dir, "Mods");
        if (Directory.Exists(modsDir))
        {
            foreach (var sub in Directory.GetDirectories(modsDir))
            {
                if (File.Exists(Path.Combine(sub, "mod_manifest.json")) || File.Exists(Path.Combine(sub, "mod.json")))
                {
                    mods.Add(Path.GetFileName(sub));
                }
            }
        }

        return new DetectedGameInstall
        {
            GameDir = dir,
            IsValid = valid,
            HasBepInEx = hasBepInEx,
            HasModTheDiceCore = hasCore,
            InstalledCoreVersion = coreVer,
            InstalledMods = mods,
            DetectionSource = source
        };
    }

    private static List<string> FindSteamRoots()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryReg(RegistryHive hive, RegistryView view, string subKey, string valueName, bool isFilePath = false)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var key = baseKey.OpenSubKey(subKey);
                var val = key?.GetValue(valueName) as string;
                if (string.IsNullOrWhiteSpace(val)) return;

                var normalized = val.Replace('/', '\\');
                if (isFilePath || File.Exists(normalized))
                {
                    normalized = Path.GetDirectoryName(normalized) ?? "";
                }

                if (!string.IsNullOrWhiteSpace(normalized) && Directory.Exists(normalized))
                {
                    roots.Add(normalized);
                }
            }
            catch { }
        }

        TryReg(RegistryHive.CurrentUser, RegistryView.Default, @"Software\Valve\Steam", "SteamPath");
        TryReg(RegistryHive.CurrentUser, RegistryView.Default, @"Software\Valve\Steam", "SteamExe", isFilePath: true);
        TryReg(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Valve\Steam", "InstallPath");
        TryReg(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");

        return roots.ToList();
    }

    private static List<string> ParseLibraryFoldersVdf(string vdfPath)
    {
        var result = new List<string>();
        if (!File.Exists(vdfPath)) return result;

        try
        {
            var text = File.ReadAllText(vdfPath);
            // Matches "path" "D:\\SteamLibrary"
            foreach (Match m in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase))
            {
                var raw = m.Groups[1].Value.Replace(@"\\", @"\");
                if (Directory.Exists(raw))
                {
                    result.Add(raw);
                }
            }
        }
        catch { }

        return result;
    }
}
