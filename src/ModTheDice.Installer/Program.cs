using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ModTheDice.Installer;

internal static class Program
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && HasCliFlag(args))
        {
            AttachConsole(-1);
            return RunCliAsync(args).GetAwaiter().GetResult();
        }

        ApplicationConfiguration.Initialize();
        string? initialDir = GetArgValue(args, "--game-dir");
        Application.Run(new MainForm(initialDir));
        return 0;
    }

    private static bool HasCliFlag(string[] args)
    {
        return args.Any(a =>
            a.Equals("--install", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--status", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("-h", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<int> RunCliAsync(string[] args)
    {
        if (args.Any(a => a.Equals("--help", StringComparison.OrdinalIgnoreCase) || a.Equals("-h", StringComparison.OrdinalIgnoreCase)))
        {
            Console.WriteLine("ModTheDice Installer (CLI & GUI)");
            Console.WriteLine("Usage:");
            Console.WriteLine("  ModTheDice-Installer.exe                      Launch GUI");
            Console.WriteLine("  ModTheDice-Installer.exe --status             Auto-detect game & show install status");
            Console.WriteLine("  ModTheDice-Installer.exe --install [options]  Install/update BepInEx + ModTheDice");
            Console.WriteLine("  ModTheDice-Installer.exe --uninstall [opts]   Uninstall ModTheDice (preserves saves & Mods/)");
            Console.WriteLine();
            Console.WriteLine("Options:");
            Console.WriteLine("  --game-dir <path>         Specify DICEOMANCER directory (auto-detected if omitted)");
            Console.WriteLine("  --mods <id1,id2,...>      Comma-separated mods (default: ModMenu,SaveSlots,ModernConsole,AchievementControl)");
            Console.WriteLine("  --payload-zip <path>      Use a local ModTheDice-Payload.zip instead of downloading");
            Console.WriteLine("  --repo <owner/repo>       GitHub repo for release downloads (default: ModTheDice/ModTheDice)");
            Console.WriteLine("  --tag <tag>               Release tag (default: latest)");
            Console.WriteLine("  --remove-bepinex          Also remove BepInEx during --uninstall");
            return 0;
        }

        string? gameDir = GetArgValue(args, "--game-dir");
        if (string.IsNullOrWhiteSpace(gameDir))
        {
            var detected = GamePathDetector.DetectAll();
            if (detected.Count == 0)
            {
                Console.Error.WriteLine("[ERROR] Could not auto-detect DICEOMANCER. Pass --game-dir \"<path>\".");
                return 2;
            }
            gameDir = detected[0].GameDir;
            Console.WriteLine($"[INFO] Auto-detected DICEOMANCER ({detected[0].DetectionSource}): {gameDir}");
        }

        if (args.Any(a => a.Equals("--status", StringComparison.OrdinalIgnoreCase)))
        {
            var info = GamePathDetector.InspectDirectory(gameDir);
            Console.WriteLine($"GameDir   : {info.GameDir}");
            Console.WriteLine($"Valid     : {info.IsValid}");
            Console.WriteLine($"BepInEx   : {info.HasBepInEx}");
            Console.WriteLine($"ModTheDice: {info.HasModTheDiceCore} ({info.InstalledCoreVersion ?? "none"})");
            Console.WriteLine($"Mods ({info.InstalledMods.Count})  : {string.Join(", ", info.InstalledMods)}");
            return info.IsValid ? 0 : 1;
        }

        if (args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)))
        {
            bool removeBep = args.Any(a => a.Equals("--remove-bepinex", StringComparison.OrdinalIgnoreCase));
            try
            {
                InstallEngine.Uninstall(gameDir, removeBep, msg => Console.WriteLine($"[INFO] {msg}"));
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[ERROR] {ex.Message}");
                return 1;
            }
        }

        if (args.Any(a => a.Equals("--install", StringComparison.OrdinalIgnoreCase)))
        {
            var modsArg = GetArgValue(args, "--mods");
            var selected = string.IsNullOrWhiteSpace(modsArg)
                ? InstallEngine.OfficialMods.Where(m => m.DefaultSelected).Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : modsArg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var opts = new InstallOptions
            {
                GameDir = gameDir,
                InstallBepInEx = true,
                SelectedMods = selected,
                LocalPayloadZip = GetArgValue(args, "--payload-zip"),
                GitHubRepo = GetArgValue(args, "--repo") ?? "ModTheDice/ModTheDice",
                ReleaseTag = GetArgValue(args, "--tag") ?? "latest"
            };

            try
            {
                await InstallEngine.InstallAsync(
                    opts,
                    msg => Console.WriteLine($"[INFO] {msg}"),
                    _ => { });
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[ERROR] {ex.Message}");
                return 1;
            }
        }

        return 0;
    }

    private static string? GetArgValue(string[] args, string key)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(key, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }
}
