# ModTheDice 安装器指南 (Olympus / Everest 风格)

`ModTheDice-Installer` 是仿照《蔚蓝（Celeste）》社区 **Olympus / Everest** 设计的 Windows 一键安装与管理工具，提供图形界面（GUI）与命令行（CLI）双模式。

---

## 主要特性

1. **全自动 Steam 游戏目录识别 (`GamePathDetector`)**：
   - 读取 Windows 注册表 `HKCU\Software\Valve\Steam` 与 `HKLM\SOFTWARE\WOW6432Node\Valve\Steam`
   - 解析 `steamapps\libraryfolders.vdf` 扫描所有磁盘分区上的 Steam 游戏库
   - 自动校验 `Diceomancer.exe` 与 `Diceomancer_Data\Managed\Assembly-CSharp.dll`
   - 同时支持手动“浏览...”选择任意目录
2. **全自动依赖与加载器部署 (`InstallEngine`)**：
   - 自动检测并下载/解压官方 **BepInEx 5.4.23.5 (x64 Mono)**
   - 自动从 GitHub Releases 下载最新 `ModTheDice-Payload.zip`（或优先使用本地 `payload/` 离线包 / 仓库本地编译产物）
   - 自由勾选要安装的官方配套 Mod（`ModMenu`、`SaveSlots`、`ModernConsole`、`AchievementControl`、`SampleMod`）
3. **安全卸载**：
   - 一键卸载 ModTheDice（可选同时卸载 BepInEx），**始终保留 `Mods/` 文件夹与玩家所有存档**
4. **双语界面**：右上角一键切换 中文 / English。

---

## 下载与使用

在 GitHub Releases 中提供两个版本（均由 GitHub Actions 自动编译）：

- **`ModTheDice-Installer-win-x64-standalone.exe`**（推荐普通玩家）：自包含 .NET 运行时，双击即用，无需额外安装任何依赖。
- **`ModTheDice-Installer-win-x64.exe`**（轻量版）：体积小巧，需要系统已安装 .NET 9 Desktop Runtime。

---

## 命令行模式 (CLI Usage)

```powershell
# 查看自动识别结果与当前安装状态
.\ModTheDice-Installer-win-x64.exe --status

# 全自动识别目录并安装默认官方 Mod 套装
.\ModTheDice-Installer-win-x64.exe --install

# 指定目录与自定义 Mod 列表 + 本地离线包安装
.\ModTheDice-Installer-win-x64.exe --install `
  --game-dir "D:\SteamLibrary\steamapps\common\DICEOMANCER" `
  --mods "ModMenu,SaveSlots,ModernConsole,AchievementControl" `
  --payload-zip ".\ModTheDice-Payload.zip"

# 卸载 ModTheDice（保留 Mods 与存档）
.\ModTheDice-Installer-win-x64.exe --uninstall

# 卸载 ModTheDice 并一并移除 BepInEx（仍保留 Mods 与存档）
.\ModTheDice-Installer-win-x64.exe --uninstall --remove-bepinex
```

---

## 本地编译与打包发布

```powershell
# 打包 ModTheDice-Payload.zip + 单文件安装器到 dist/
.\scripts\package-release.ps1 -SelfContainedInstaller
```

GitHub Actions 工作流 `.github/workflows/build-installer.yml` 会在每次推送代码和创建 `v*` 标签时自动编译安装器并附加到对应 Release。
