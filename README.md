# ModTheDice — DICEOMANCER Mod Loader & Framework

> **DICEOMANCER（骰子浪游者）** 开源模组加载器、Mod 开发框架、内置 GitHub 模组下载器、Olympus 风格一键安装器，以及用于 AI/自动化实机验证的 MCP 工具集。

[![Build Installer & CI](https://github.com/ModTheDice/ModTheDice/actions/workflows/build-installer.yml/badge.svg)](https://github.com/ModTheDice/ModTheDice/actions/workflows/build-installer.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-amber.svg)](LICENSE)

---

## 核心特性 (Features)

ModTheDice 融合了多个成熟社区生态的优秀设计理念：

- **Slay the Spire 2 (`ModManager` + `BaseLib`) 风格架构**
  - `Mods/<ModId>/mod_manifest.json` 清单发现、Kahn 拓扑依赖排序与冲突检测
  - `[ModInitializer]` / `IDiceMod` 入口 + `Harmony.PatchAll` 自动兜底
  - `[DiceCard]` / `[DiceRelic]` / `[DiceKeyword]` + `ModConfig` 程序集自动扫描注册
  - 原生反射工厂 Transpiler（注入 7 个游戏工厂的 `Type.GetType` / `Activator.CreateInstance`）
  - **模组隔离存档 (`MODDED_FULLVERSAVE/`)**：仅当加载了 `affects_gameplay: true` 的玩法 Mod 时启用，纯 QoL Mod 保持原版存档与 Steam 成就兼容
  - 内置 `validate_mods` 静态诊断器（检测缺失本地化、SmartFormat 占位符错误与未注册工厂）
- **内置 GitHub 模组下载器 (`ModDownloader`)**
  - 支持直接通过 GitHub 仓库链接（`https://github.com/owner/repo`）、Release 标签链接、`owner/repo` 或 `.zip` 直链一键安装与更新模组
  - 智能处理 Windows 上已加载 DLL 文件锁定（自动暂存至 `Mods/.pending_updates/`，下次启动前无缝替换）
  - 支持在游戏内 `ModMenu`（「+ GitHub安装」面板）可视化安装，或通过控制台命令 `install_mod <url>` / `mod_preview <url>` 执行
- **官方独立模组生态（各自独立仓库与 Release Actions）**
  - [**ModTheDice-ModMenu**](https://github.com/ModTheDice/ModTheDice-ModMenu) — 原版绘本风模组工坊、MCM 配置面板与 GitHub 模组下载器 UI（`F8` / 主菜单入口）
  - [**ModTheDice-SaveSlots**](https://github.com/ModTheDice/ModTheDice-SaveSlots) — 杀戮尖塔风格 3 槽位独立存档切换器、重命名与清空
  - [**ModTheDice-ModernConsole**](https://github.com/ModTheDice/ModTheDice-ModernConsole) — `F9` / `` ` `` 现代终端控制台（Tab 补全、历史反向搜索、复制、等宽 CJK 字体）
  - [**ModTheDice-AchievementControl**](https://github.com/ModTheDice/ModTheDice-AchievementControl) — Steam 成就三档控制（默认 / 永远允许 / 永远阻止）
  - [**ModTheDice-SampleMod**](https://github.com/ModTheDice/ModTheDice-SampleMod) — 官方示例模组（自定义 1D6 卡牌、遗物、关键词、JSON 数据包与多语言）
- **Celeste Olympus / Everest 风格一键安装器 (`ModTheDice.Installer`)**
  - 自动读取 Windows 注册表与 Steam `libraryfolders.vdf` 识别 DICEOMANCER 安装目录
  - 自动下载/部署 BepInEx 5.4.23.5 (x64 Mono)、`ModTheDice.Core` 与勾选的官方独立 Mod
  - 支持 GUI 与 CLI (`--install`, `--uninstall`, `--status`) 双模式，卸载时始终保留 `Mods/` 与玩家存档
- **开源实机调试 MCP 服务器 (`mcp/modthedice_mcp.py`)**
  - 零第三方依赖（纯 Python 标准库），通过双层架构（进程/日志/截图底层控制 + 默认关闭、按需开启且带本地令牌鉴权的 HTTP Debug Bridge `127.0.0.1:27182`）支持 AI Agent 直接构建、部署、启动、检查卡牌/遗物/战斗状态、执行控制台命令与实机截图验证

---

## 玩家快速安装 (Quick Start for Players)

1. 前往 [**Releases**](https://github.com/ModTheDice/ModTheDice/releases) 下载 `ModTheDice-Installer-win-x64-standalone.exe`（或轻量版 `ModTheDice-Installer-win-x64.exe`）。
2. 双击运行安装器，程序会自动识别你的 Steam `DICEOMANCER` 目录（也可点击“浏览...”手动选择）。
3. 勾选希望安装的官方配套 Mod（默认推荐勾选 `ModMenu`、`SaveSlots`、`ModernConsole`、`AchievementControl`）。
4. 点击 **「一键安装 / 更新」**，完成后点击 **「启动游戏」** 即可体验！
5. 后续在游戏内打开 **模组工坊 (`F8`) -> 「+ GitHub安装」**，粘贴任意 Mod 的 GitHub 链接即可直接下载安装。

> 详细说明与命令行用法见 [docs/INSTALLER.md](docs/INSTALLER.md)。

---

## 仓库结构 (Repository Layout)

```text
ModTheDice/
├── src/
│   ├── ModTheDice.Core/                # 核心加载器、Harmony 补丁、注册表、事件总线、配置、GitHub 下载器与 Debug Bridge
│   └── ModTheDice.Installer/           # Olympus/Everest 风格一键安装器 (WinForms GUI + CLI，支持拉取独立官方 Mod 仓库)
├── mcp/
│   └── modthedice_mcp.py               # 开源 MCP 实机测试服务器 (stdio JSON-RPC)
├── scripts/
│   ├── setup-bepinex.ps1               # 开发者本地自动拉取 BepInEx 5.4.23.5
│   ├── deploy.ps1                      # 一键编译并部署 ModTheDice.Core 到游戏目录
│   └── package-release.ps1             # 打包发布用 ModTheDice-Payload.zip 与安装器
├── docs/
│   ├── MOD_DEVELOPMENT_GUIDE.md        # 完整 Mod 开发指南
│   ├── API_REFERENCE.md                # ModTheDice.Core API 参考文档
│   ├── MCP_SERVER.md                   # MCP 实机调试服务器配置与工具文档
│   └── INSTALLER.md                    # 安装器使用与自定义构建指南
└── .github/workflows/
    └── build-installer.yml             # GitHub Actions 自动编译安装器与发布工作流
```

---

## 开发者快速开始 (Quick Start for Developers)

### 前置条件
- 已安装 Steam 版 **DICEOMANCER**（Windows x64）
- [.NET SDK 9.0](https://dotnet.microsoft.com/download)（Mod 项目目标框架为 `netstandard2.1`，安装器目标框架为 `net9.0-windows`）

### 一键编译并部署 Core 到本地游戏目录

```powershell
# 首次运行会自动下载 BepInEx 5.4.23.5 (x64 Mono) 并安装到游戏目录
.\scripts\deploy.ps1 -GameDir "C:\Program Files (x86)\Steam\steamapps\common\DICEOMANCER"
```

### 阅读文档
- **[Mod 开发指南 (MOD_DEVELOPMENT_GUIDE.md)](docs/MOD_DEVELOPMENT_GUIDE.md)** — 从零编写你的第一个卡牌 / 遗物 / UI / 配置 Mod
- **[API 参考手册 (API_REFERENCE.md)](docs/API_REFERENCE.md)** — `ContentRegistry`、`CustomCard`、`DiceEvents`、`ModConfig`、`ModDownloader`、`SaveIsolationPatches` 等全部 API
- **[MCP 实机调试文档 (MCP_SERVER.md)](docs/MCP_SERVER.md)** — 将 `modthedice_mcp.py` 接入 Antigravity / Claude / Cursor
- **[安装器文档 (INSTALLER.md)](docs/INSTALLER.md)** — 安装器自动识别机制、CLI 参数与离线打包说明

---

## 免责声明 (Disclaimer)

ModTheDice 是一个开源社区模组加载器项目，与 DICEOMANCER 原开发团队无关。本仓库不包含任何 DICEOMANCER 游戏本体资产或受版权保护的程序集。
