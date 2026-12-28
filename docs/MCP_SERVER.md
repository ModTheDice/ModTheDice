# ModTheDice MCP 实机调试服务器 (`mcp/modthedice_mcp.py`)

`mcp/modthedice_mcp.py` 是一个开源的 **Model Context Protocol (MCP)** 服务器（零第三方依赖，纯 Python 3.10+ 标准库），用于让 AI Coding Agent（如 Antigravity、Claude Desktop、Cursor、Windsurf 等）直接对运行中的 **DICEOMANCER** 游戏执行编译、部署、启动、日志排查、实机控制台交互、内存状态检视与窗口截图验证。

---

## 双层容错架构 (Two-Layer Architecture)

```text
AI Agent (Antigravity / Claude / Cursor)
        │  stdio JSON-RPC (MCP)
        ▼
  mcp/modthedice_mcp.py
   ├── Layer 1 (底层进程与文件，即使游戏崩溃也能工作)
   │     ├── build_and_deploy   编译解决方案并部署到游戏目录
   │     ├── launch_game        通过 Steam 协议启动并等待 Bridge 就绪
   │     ├── stop_game          安全结束游戏进程
   │     ├── game_status        进程状态 + Bridge 健康 + 日志摘要
   │     ├── read_logs          读取 BepInEx/LogOutput.log 与 Player.log
   │     ├── list_mod_files     列出已部署的插件与 Mod 文件
   │     └── capture_screenshot 使用 Win32 PrintWindow 截取游戏画面（支持后台窗口）
   └── Layer 2 (游戏内 HTTP Debug Bridge: http://127.0.0.1:27182)
         ├── game_health        场景、语言、已加载 Mod 数、Harmony 补丁计数、存档状态
         ├── game_console       在 Unity 主线程执行任意 ModTheDice 控制台命令
         ├── inspect_cards      检视已注册/已注入卡牌（含本地化文本与数值）
         ├── inspect_relics     检视已注册/已注入遗物
         ├── inspect_battle     检视实时战斗状态（玩家/敌人 HP、手牌、遗物、回合）
         ├── inspect_ui         遍历当前活动 UGUI 按钮与层级
         └── click_ui           按名称或文本触发 UGUI 按钮点击
```

> **安全说明（重要）**：
> - 为保护普通玩家免受恶意网页跨站攻击，游戏内 `DebugBridgeServer` **默认关闭**（`EnableDebugBridge = false`）。
> - 开发者进行本地实机调试时，请在 `<GameDir>/BepInEx/config/com.modthedice.core.cfg` 的 `[Debug]` 段将 `EnableDebugBridge = true`。
> - 开启后，桥接服务仅监听 `127.0.0.1:27182`，每次启动自动生成随机 256-bit 令牌写入 `BepInEx/config/ModTheDice/debug_bridge.token`，并强制校验 `X-ModTheDice-Token`、回环 `Host`、`POST + application/json`、请求体大小上限（1 MB），同时拒绝一切携带浏览器 `Origin` 头的跨站请求。
> - `mcp/modthedice_mcp.py` 会自动读取上述 `debug_bridge.token` 文件，无需手动复制令牌。

---

## 接入配置示例

### Antigravity / Claude Desktop / Cursor (`mcp_config.json`)

```json
{
  "mcpServers": {
    "modthedice": {
      "command": "python",
      "args": [
        "C:/path/to/ModTheDice/mcp/modthedice_mcp.py"
      ],
      "env": {
        "DICEOMANCER_DIR": "C:/Program Files (x86)/Steam/steamapps/common/DICEOMANCER",
        "MODTHEDICE_REPO": "C:/path/to/ModTheDice",
        "MODTHEDICE_BRIDGE_URL": "http://127.0.0.1:27182"
      }
    }
  }
}
```

### 环境变量

| 变量名（及兼容别名） | 默认值 | 说明 |
|---|---|---|
| `DICEOMANCER_DIR` / `MODTHEDICE_GAME_DIR` | `C:\Program Files (x86)\Steam\steamapps\common\DICEOMANCER` | 游戏安装目录 |
| `MODTHEDICE_REPO` / `MODTHEDICE_REPO_DIR` | 自动取 `mcp/` 的上级目录 | ModTheDice 源码仓库目录 |
| `MODTHEDICE_BRIDGE_URL` / `MODTHEDICE_BRIDGE_PORT` | `http://127.0.0.1:27182`（端口 `27182`） | 游戏内 Debug Bridge 地址或端口 |
| `MODTHEDICE_BRIDGE_TOKEN` | 自动读取 `<GameDir>/BepInEx/config/ModTheDice/debug_bridge.token` | 可选：覆盖认证令牌（需与游戏配置一致） |

---

## 典型 AI 自动化验证工作流

1. 修改 Mod C# 代码后调用 `stop_game` -> `build_and_deploy` -> `launch_game`。
2. 调用 `game_health` 与 `read_logs` 验证 0 报错、所有补丁与 Mod 成功加载。
3. 调用 `game_console("validate_mods")` 验证本地化与 SmartFormat 占位符。
4. 调用 `game_console("modmenu select AchievementControl")` -> `capture_screenshot` 进行实机画面视觉验收。
5. 进入战斗后调用 `game_console("card SampleDiceStrikeCard; relic SampleLuckyCharm")` -> `inspect_battle` 验证战斗逻辑。
