using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace ModTheDice.Installer;

/// <summary>
/// Olympus / Everest-inspired Windows GUI installer styled in DICEOMANCER's
/// warm storybook parchment, espresso-ink header, and tangerine-orange accents.
/// </summary>
public sealed class MainForm : Form
{
    private static readonly Color HeaderBg = ColorTranslator.FromHtml("#31241E");
    private static readonly Color ParchmentBg = ColorTranslator.FromHtml("#F5EEDB");
    private static readonly Color CardBg = ColorTranslator.FromHtml("#FCF8EE");
    private static readonly Color InkDark = ColorTranslator.FromHtml("#2E221C");
    private static readonly Color InkMuted = ColorTranslator.FromHtml("#6E5C4E");
    private static readonly Color Tangerine = ColorTranslator.FromHtml("#EE7B18");
    private static readonly Color Sage = ColorTranslator.FromHtml("#4B8857");
    private static readonly Color Crimson = ColorTranslator.FromHtml("#C24B3E");
    private static readonly Color NeutralBtn = ColorTranslator.FromHtml("#E4D7B9");

    private bool _zh = System.Globalization.CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    private readonly TextBox _pathBox = new();
    private readonly Label _statusLabel = new();
    private readonly CheckedListBox _modList = new();
    private readonly CheckBox _chkRemoveBepInEx = new();
    private readonly ProgressBar _progressBar = new();
    private readonly TextBox _logBox = new();
    private readonly Button _btnInstall = new();
    private readonly Button _btnUninstall = new();
    private readonly Button _btnLaunch = new();
    private readonly Button _btnOpenMods = new();
    private readonly Button _btnBrowse = new();
    private readonly Button _btnAutoDetect = new();
    private readonly Button _btnLang = new();
    private readonly Label _lblTitle = new();
    private readonly Label _lblSub = new();
    private readonly Label _lblGameDir = new();
    private readonly Label _lblMods = new();

    private bool _busy;

    public MainForm(string? initialGameDir = null)
    {
        Text = "ModTheDice Installer — DICEOMANCER Mod Loader";
        Size = new Size(760, 680);
        MinimumSize = new Size(720, 640);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = ParchmentBg;
        ForeColor = InkDark;
        Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);

        BuildLayout();
        ApplyLanguage();

        if (!string.IsNullOrWhiteSpace(initialGameDir))
        {
            _pathBox.Text = initialGameDir;
            RefreshDetectionStatus();
        }
        else
        {
            RunAutoDetect();
        }
    }

    private void BuildLayout()
    {
        // Top Header Ribbon
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 76,
            BackColor = HeaderBg,
            Padding = new Padding(20, 12, 16, 12)
        };

        _lblTitle.AutoSize = true;
        _lblTitle.ForeColor = ColorTranslator.FromHtml("#F7F1D8");
        _lblTitle.Font = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold);
        _lblTitle.Location = new Point(20, 12);

        _lblSub.AutoSize = true;
        _lblSub.ForeColor = ColorTranslator.FromHtml("#D8C6A3");
        _lblSub.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular);
        _lblSub.Location = new Point(22, 44);

        _btnLang.Size = new Size(92, 30);
        _btnLang.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _btnLang.Location = new Point(header.Width - 112, 22);
        StyleButton(_btnLang, NeutralBtn, InkDark);
        _btnLang.Click += (_, _) =>
        {
            _zh = !_zh;
            ApplyLanguage();
            RefreshDetectionStatus();
        };

        header.Controls.Add(_lblTitle);
        header.Controls.Add(_lblSub);
        header.Controls.Add(_btnLang);
        Controls.Add(header);

        // Main Content Container
        var body = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(20, 14, 20, 14)
        };
        Controls.Add(body);
        body.BringToFront();

        int y = 8;

        // 1. Game Path Section
        _lblGameDir.AutoSize = true;
        _lblGameDir.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
        _lblGameDir.Location = new Point(20, y);
        body.Controls.Add(_lblGameDir);
        y += 26;

        _pathBox.Location = new Point(20, y);
        _pathBox.Size = new Size(500, 28);
        _pathBox.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _pathBox.BackColor = CardBg;
        _pathBox.ForeColor = InkDark;
        _pathBox.BorderStyle = BorderStyle.FixedSingle;
        _pathBox.TextChanged += (_, _) => RefreshDetectionStatus();
        body.Controls.Add(_pathBox);

        _btnBrowse.Location = new Point(528, y - 1);
        _btnBrowse.Size = new Size(88, 30);
        _btnBrowse.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        StyleButton(_btnBrowse, NeutralBtn, InkDark);
        _btnBrowse.Click += (_, _) => BrowseForGameDir();
        body.Controls.Add(_btnBrowse);

        _btnAutoDetect.Location = new Point(622, y - 1);
        _btnAutoDetect.Size = new Size(96, 30);
        _btnAutoDetect.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        StyleButton(_btnAutoDetect, NeutralBtn, InkDark);
        _btnAutoDetect.Click += (_, _) => RunAutoDetect();
        body.Controls.Add(_btnAutoDetect);

        y += 36;

        _statusLabel.Location = new Point(20, y);
        _statusLabel.Size = new Size(698, 26);
        _statusLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _statusLabel.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
        body.Controls.Add(_statusLabel);
        y += 32;

        // 2. Official Bundled Mods Checklist
        _lblMods.AutoSize = true;
        _lblMods.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
        _lblMods.Location = new Point(20, y);
        body.Controls.Add(_lblMods);
        y += 26;

        _modList.Location = new Point(20, y);
        _modList.Size = new Size(698, 152);
        _modList.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _modList.BackColor = CardBg;
        _modList.ForeColor = InkDark;
        _modList.CheckOnClick = true;
        _modList.BorderStyle = BorderStyle.FixedSingle;
        body.Controls.Add(_modList);
        y += 162;

        // 3. Action Buttons Row
        _btnInstall.Location = new Point(20, y);
        _btnInstall.Size = new Size(210, 42);
        StyleButton(_btnInstall, Tangerine, Color.White, 10.5f, FontStyle.Bold);
        _btnInstall.Click += async (_, _) => await RunInstallAsync();
        body.Controls.Add(_btnInstall);

        _btnLaunch.Location = new Point(240, y);
        _btnLaunch.Size = new Size(165, 42);
        StyleButton(_btnLaunch, Sage, Color.White, 10f, FontStyle.Bold);
        _btnLaunch.Click += (_, _) => LaunchGame();
        body.Controls.Add(_btnLaunch);

        _btnOpenMods.Location = new Point(415, y);
        _btnOpenMods.Size = new Size(140, 42);
        StyleButton(_btnOpenMods, NeutralBtn, InkDark, 9.5f, FontStyle.Bold);
        _btnOpenMods.Click += (_, _) => OpenModsFolder();
        body.Controls.Add(_btnOpenMods);

        _btnUninstall.Location = new Point(565, y);
        _btnUninstall.Size = new Size(153, 42);
        _btnUninstall.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        StyleButton(_btnUninstall, Crimson, Color.White, 9.5f, FontStyle.Bold);
        _btnUninstall.Click += (_, _) => RunUninstall();
        body.Controls.Add(_btnUninstall);

        y += 50;

        _chkRemoveBepInEx.Location = new Point(20, y);
        _chkRemoveBepInEx.AutoSize = true;
        _chkRemoveBepInEx.ForeColor = InkMuted;
        body.Controls.Add(_chkRemoveBepInEx);
        y += 28;

        // 4. Progress Bar & Output Log
        _progressBar.Location = new Point(20, y);
        _progressBar.Size = new Size(698, 18);
        _progressBar.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _progressBar.Style = ProgressBarStyle.Continuous;
        body.Controls.Add(_progressBar);
        y += 26;

        _logBox.Location = new Point(20, y);
        _logBox.Size = new Size(698, 140);
        _logBox.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _logBox.Multiline = true;
        _logBox.ReadOnly = true;
        _logBox.ScrollBars = ScrollBars.Vertical;
        _logBox.BackColor = ColorTranslator.FromHtml("#261F1C");
        _logBox.ForeColor = ColorTranslator.FromHtml("#EFE6D0");
        _logBox.Font = new Font("Consolas", 9.5f);
        _logBox.BorderStyle = BorderStyle.FixedSingle;
        body.Controls.Add(_logBox);
    }

    private static void StyleButton(Button btn, Color bg, Color fg, float fontSize = 9.5f, FontStyle style = FontStyle.Regular)
    {
        btn.FlatStyle = FlatStyle.Flat;
        btn.FlatAppearance.BorderSize = 2;
        btn.FlatAppearance.BorderColor = InkDark;
        btn.BackColor = bg;
        btn.ForeColor = fg;
        btn.Font = new Font("Microsoft YaHei UI", fontSize, style);
        btn.Cursor = Cursors.Hand;
    }

    private void ApplyLanguage()
    {
        _lblTitle.Text = _zh ? "ModTheDice 安装器" : "ModTheDice Installer";
        _lblSub.Text = _zh
            ? "DICEOMANCER（骰子浪游者）模组加载器一站式安装与更新工具"
            : "One-click ModLoader & official mod installer for DICEOMANCER";
        _btnLang.Text = _zh ? "English" : "中文";
        _lblGameDir.Text = _zh ? "DICEOMANCER 游戏目录（自动识别 Steam 路径）" : "DICEOMANCER Game Directory (Auto-Detected)";
        _btnBrowse.Text = _zh ? "浏览..." : "Browse...";
        _btnAutoDetect.Text = _zh ? "自动识别" : "Auto-Detect";
        _lblMods.Text = _zh ? "选择要安装的官方配套 Mod：" : "Select Official Bundled Mods:";
        _btnInstall.Text = _zh ? "一键安装 / 更新" : "Install / Update";
        _btnLaunch.Text = _zh ? "启动游戏" : "Launch Game";
        _btnOpenMods.Text = _zh ? "打开 Mods 目录" : "Open Mods";
        _btnUninstall.Text = _zh ? "卸载加载器" : "Uninstall";
        _chkRemoveBepInEx.Text = _zh
            ? "卸载时一并移除 BepInEx 框架（始终保留 Mods 与玩家存档）"
            : "Also remove BepInEx on uninstall (always preserves Mods & player saves)";

        // Preserve check states when rebuilding mod list labels
        var checkedStates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _modList.Items.Count && i < InstallEngine.OfficialMods.Length; i++)
        {
            checkedStates[InstallEngine.OfficialMods[i].Id] = _modList.GetItemChecked(i);
        }

        _modList.Items.Clear();
        foreach (var m in InstallEngine.OfficialMods)
        {
            var label = _zh ? $"{m.DisplayNameZh}  —  {m.DescriptionZh}" : $"{m.DisplayNameEn}  —  {m.DescriptionEn}";
            bool isChecked = checkedStates.TryGetValue(m.Id, out var prev) ? prev : m.DefaultSelected;
            _modList.Items.Add(label, isChecked);
        }
    }

    private void RunAutoDetect()
    {
        var found = GamePathDetector.DetectAll();
        if (found.Count > 0)
        {
            _pathBox.Text = found[0].GameDir;
            AppendLog(_zh
                ? $"已自动识别 DICEOMANCER 目录（来源：{found[0].DetectionSource}）：{found[0].GameDir}"
                : $"Auto-detected DICEOMANCER ({found[0].DetectionSource}): {found[0].GameDir}");
        }
        else
        {
            AppendLog(_zh
                ? "未能自动找到 DICEOMANCER，请点击“浏览...”手动选择包含 Diceomancer.exe 的目录。"
                : "Could not auto-detect DICEOMANCER. Click 'Browse...' to select the folder containing Diceomancer.exe.");
        }
        RefreshDetectionStatus();
    }

    private void BrowseForGameDir()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = _zh ? "请选择 DICEOMANCER 游戏根目录（包含 Diceomancer.exe）" : "Select DICEOMANCER game folder (containing Diceomancer.exe)",
            SelectedPath = Directory.Exists(_pathBox.Text) ? _pathBox.Text : ""
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _pathBox.Text = dlg.SelectedPath;
            RefreshDetectionStatus();
        }
    }

    private void RefreshDetectionStatus()
    {
        var info = GamePathDetector.InspectDirectory(_pathBox.Text);
        if (!info.IsValid)
        {
            _statusLabel.ForeColor = Crimson;
            _statusLabel.Text = _zh
                ? "✕ 未检测到有效的 Diceomancer.exe"
                : "✕ Valid Diceomancer.exe not found in this directory";
            _btnInstall.Enabled = !_busy && false;
            _btnUninstall.Enabled = false;
            _btnOpenMods.Enabled = false;
            return;
        }

        _btnInstall.Enabled = !_busy;
        _btnUninstall.Enabled = !_busy && (info.HasModTheDiceCore || info.HasBepInEx);
        _btnOpenMods.Enabled = true;

        if (info.HasModTheDiceCore && info.HasBepInEx)
        {
            _statusLabel.ForeColor = Sage;
            _statusLabel.Text = _zh
                ? $"✓ 已安装 ModTheDice ({info.InstalledCoreVersion ?? "v0.1.0"}) + BepInEx  |  已发现 {info.InstalledMods.Count} 个 Mod"
                : $"✓ ModTheDice ({info.InstalledCoreVersion ?? "v0.1.0"}) + BepInEx installed  |  {info.InstalledMods.Count} mod(s) found";
        }
        else if (info.HasBepInEx)
        {
            _statusLabel.ForeColor = Tangerine;
            _statusLabel.Text = _zh
                ? "● 已检测到游戏与 BepInEx，尚未安装 ModTheDice Core"
                : "● Game & BepInEx detected; ModTheDice Core not installed yet";
        }
        else
        {
            _statusLabel.ForeColor = InkMuted;
            _statusLabel.Text = _zh
                ? "● 已检测到原版 DICEOMANCER（准备一键安装 BepInEx + ModTheDice）"
                : "● Vanilla DICEOMANCER detected (ready to install BepInEx + ModTheDice)";
        }
    }

    private async Task RunInstallAsync()
    {
        if (_busy) return;
        SetBusy(true);
        _progressBar.Value = 0;

        try
        {
            var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < InstallEngine.OfficialMods.Length && i < _modList.Items.Count; i++)
            {
                if (_modList.GetItemChecked(i))
                {
                    selected.Add(InstallEngine.OfficialMods[i].Id);
                }
            }

            var opts = new InstallOptions
            {
                GameDir = _pathBox.Text.Trim(),
                InstallBepInEx = true,
                SelectedMods = selected
            };

            await InstallEngine.InstallAsync(
                opts,
                msg => AppendLog(msg),
                pct => Invoke(() => _progressBar.Value = Math.Clamp(pct, 0, 100)));

            RefreshDetectionStatus();
            MessageBox.Show(
                this,
                _zh ? "ModTheDice 安装完成！现在可以点击“启动游戏”进入骰子浪游者。" : "ModTheDice installation complete! You can now launch DICEOMANCER.",
                "ModTheDice",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppendLog("[ERROR] " + ex.Message);
            MessageBox.Show(this, ex.Message, _zh ? "安装失败" : "Install Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false);
            RefreshDetectionStatus();
        }
    }

    private void RunUninstall()
    {
        if (_busy) return;
        var confirm = MessageBox.Show(
            this,
            _zh ? "确定要卸载 ModTheDice 加载器吗？（您的 Mods 目录与所有游戏存档将被保留）" : "Uninstall ModTheDice loader? (Your Mods/ folder and all save files will be preserved.)",
            "ModTheDice",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);

        if (confirm != DialogResult.Yes) return;

        try
        {
            InstallEngine.Uninstall(_pathBox.Text.Trim(), _chkRemoveBepInEx.Checked, AppendLog);
            RefreshDetectionStatus();
        }
        catch (Exception ex)
        {
            AppendLog("[ERROR] " + ex.Message);
            MessageBox.Show(this, ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void LaunchGame()
    {
        try
        {
            Process.Start(new ProcessStartInfo($"steam://rungameid/{GamePathDetector.SteamAppId}") { UseShellExecute = true });
            AppendLog(_zh ? "已通过 Steam 启动 DICEOMANCER..." : "Launching DICEOMANCER via Steam...");
        }
        catch (Exception ex)
        {
            AppendLog("[ERROR] " + ex.Message);
        }
    }

    private void OpenModsFolder()
    {
        try
        {
            var modsDir = Path.Combine(_pathBox.Text.Trim(), "Mods");
            Directory.CreateDirectory(modsDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{modsDir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppendLog("[ERROR] " + ex.Message);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _btnInstall.Enabled = !busy;
        _btnUninstall.Enabled = !busy;
        _btnBrowse.Enabled = !busy;
        _btnAutoDetect.Enabled = !busy;
        _modList.Enabled = !busy;
    }

    private void AppendLog(string message)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => AppendLog(message));
            return;
        }
        _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
    }
}
