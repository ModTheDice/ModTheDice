#!/usr/bin/env python3
"""
ModTheDice MCP Server (Stdio JSON-RPC 2.0, zero external dependencies).

Two-layer resilient architecture for live DICEOMANCER mod verification:
  Layer 1 (OS/Process/Log Hook - always available even if the game crashes or fails to boot):
    - game_status, launch_game, stop_game, read_logs, build_and_deploy, list_mod_files, capture_screenshot
  Layer 2 (In-Game Mod Debug Bridge over 127.0.0.1:27182 - live memory inspection & automation):
    - game_health, game_console, inspect_cards, inspect_relics, inspect_battle, inspect_ui, click_ui
"""

import ctypes
import ctypes.wintypes as wintypes
import json
import os
import re
import struct
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import zlib
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

_DEFAULT_REPO_DIR = Path(__file__).resolve().parent.parent
GAME_DIR = Path(
    os.environ.get("DICEOMANCER_DIR")
    or os.environ.get("MODTHEDICE_GAME_DIR")
    or r"C:\Program Files (x86)\Steam\steamapps\common\DICEOMANCER"
)
REPO_DIR = Path(
    os.environ.get("MODTHEDICE_REPO")
    or os.environ.get("MODTHEDICE_REPO_DIR")
    or str(_DEFAULT_REPO_DIR)
)
_EXPLICIT_BRIDGE_URL = (os.environ.get("MODTHEDICE_BRIDGE_URL") or "").strip().rstrip("/")
if _EXPLICIT_BRIDGE_URL:
    BRIDGE_BASE = _EXPLICIT_BRIDGE_URL
    _parsed_bridge = urllib.parse.urlparse(BRIDGE_BASE)
    BRIDGE_PORT = _parsed_bridge.port or 27182
else:
    BRIDGE_PORT = int(os.environ.get("MODTHEDICE_BRIDGE_PORT", "27182"))
    BRIDGE_BASE = f"http://127.0.0.1:{BRIDGE_PORT}"

SCREENSHOT_DIR = REPO_DIR / "artifacts" / "screenshots"

SERVER_INFO = {
    "name": "modthedice-mcp",
    "version": "0.2.0",
}


def resolve_bridge_token() -> str:
    env_tok = (os.environ.get("MODTHEDICE_BRIDGE_TOKEN") or "").strip()
    if env_tok:
        return env_tok
    token_file = GAME_DIR / "BepInEx" / "config" / "ModTheDice" / "debug_bridge.token"
    try:
        if token_file.exists():
            return token_file.read_text(encoding="utf-8", errors="ignore").strip()
    except Exception:
        pass
    return ""


# ---------------------------------------------------------------------------
# Layer 1: OS / Process / Log / Screenshot helpers (crash-resilient)
# ---------------------------------------------------------------------------

def get_game_processes() -> List[Dict[str, Any]]:
    ps = (
        "Get-Process -Name Diceomancer -ErrorAction SilentlyContinue | "
        "Select-Object Id, ProcessName, MainWindowTitle, @{N='WorkingSetMB';E={[math]::Round($_.WorkingSet64/1MB,1)}}, "
        "@{N='StartTime';E={try{$_.StartTime.ToString('o')}catch{''}}} | ConvertTo-Json -Compress"
    )
    res = subprocess.run(
        ["powershell", "-NoProfile", "-Command", ps],
        capture_output=True, text=True, timeout=10
    )
    out = (res.stdout or "").strip()
    if not out:
        return []
    try:
        parsed = json.loads(out)
        return parsed if isinstance(parsed, list) else [parsed]
    except Exception:
        return []


def find_unity_player_log() -> Optional[Path]:
    local_low = Path(os.environ.get("USERPROFILE", "")) / "AppData" / "LocalLow"
    if not local_low.exists():
        return None
    for candidate in [
        local_low / "UltraPiggyStudio" / "Diceomancer" / "Player.log",
        local_low / "UltraPiggy" / "Diceomancer" / "Player.log",
    ]:
        if candidate.exists():
            return candidate
    # Fallback search
    for p in local_low.glob("*/*/Player.log"):
        if "diceomancer" in str(p).lower():
            return p
    return None


def find_save_root() -> Optional[Path]:
    pl = find_unity_player_log()
    if pl:
        return pl.parent
    local_low = Path(os.environ.get("USERPROFILE", "")) / "AppData" / "LocalLow"
    if local_low.exists():
        for d in local_low.glob("*/*"):
            if "diceomancer" in str(d).lower() and d.is_dir():
                return d
    return None


def read_tail_lines(path: Path, tail: int = 120, pattern: str = "") -> Dict[str, Any]:
    if not path.exists():
        return {"exists": False, "path": str(path), "lines": []}
    try:
        text = path.read_text(encoding="utf-8", errors="replace")
    except Exception as ex:
        return {"exists": True, "path": str(path), "error": str(ex), "lines": []}
    lines = text.splitlines()
    total = len(lines)
    if pattern:
        try:
            rx = re.compile(pattern, re.IGNORECASE)
            lines = [ln for ln in lines if rx.search(ln)]
        except re.error:
            low = pattern.lower()
            lines = [ln for ln in lines if low in ln.lower()]
    if tail > 0 and len(lines) > tail:
        lines = lines[-tail:]
    return {
        "exists": True,
        "path": str(path),
        "total_lines": total,
        "returned_lines": len(lines),
        "mtime": time.strftime("%Y-%m-%d %H:%M:%S", time.localtime(path.stat().st_mtime)),
        "lines": lines,
    }


def bridge_request(method: str, path: str, query: Optional[Dict[str, Any]] = None, body: Optional[Dict[str, Any]] = None, timeout: float = 5.0) -> Tuple[bool, Any]:
    url = BRIDGE_BASE + path
    if query:
        qs = urllib.parse.urlencode({k: v for k, v in query.items() if v is not None and v != ""})
        if qs:
            url += "?" + qs
    data = None
    headers: Dict[str, str] = {}
    token = resolve_bridge_token()
    if token:
        headers["X-ModTheDice-Token"] = token
    if body is not None:
        data = json.dumps(body).encode("utf-8")
        headers["Content-Type"] = "application/json"
    elif method.upper() == "POST":
        data = b"{}"
        headers["Content-Type"] = "application/json"
    req = urllib.request.Request(url, data=data, headers=headers, method=method)
    # Bypass any system HTTP proxy when connecting to local 127.0.0.1 debug bridge
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    try:
        with opener.open(req, timeout=timeout) as resp:
            raw = resp.read().decode("utf-8", errors="replace")
            return True, json.loads(raw)
    except urllib.error.HTTPError as ex:
        raw_err = ""
        try:
            raw_err = ex.read().decode("utf-8", errors="replace")
            parsed_err = json.loads(raw_err)
            if isinstance(parsed_err, dict):
                parsed_err.setdefault("http_status", ex.code)
                parsed_err.setdefault("bridge_reachable", True)
                return False, parsed_err
        except Exception:
            pass
        return False, {"ok": False, "bridge_reachable": True, "http_status": ex.code, "error": f"HTTP {ex.code}: {raw_err or ex.reason}"}
    except urllib.error.URLError as ex:
        return False, {
            "ok": False,
            "bridge_reachable": False,
            "error": f"Bridge unreachable at {url}: {ex} (ensure EnableDebugBridge = true in BepInEx/config/com.modthedice.core.cfg)",
        }
    except Exception as ex:
        return False, {"ok": False, "bridge_reachable": False, "error": str(ex)}


def encode_png(width: int, height: int, rgb_bytes: bytes) -> bytes:
    def chunk(tag: bytes, payload: bytes) -> bytes:
        crc = zlib.crc32(tag + payload) & 0xFFFFFFFF
        return struct.pack(">I", len(payload)) + tag + payload + struct.pack(">I", crc)

    stride = width * 3
    raw = bytearray()
    for y in range(height):
        raw.append(0)
        start = y * stride
        raw.extend(rgb_bytes[start:start + stride])
    ihdr = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    return (
        b"\x89PNG\r\n\x1a\n"
        + chunk(b"IHDR", ihdr)
        + chunk(b"IDAT", zlib.compress(bytes(raw), level=6))
        + chunk(b"IEND", b"")
    )


def capture_game_window_png(filename: Optional[str] = None) -> Dict[str, Any]:
    user32 = ctypes.windll.user32
    gdi32 = ctypes.windll.gdi32

    procs = get_game_processes()
    if not procs:
        return {"ok": False, "error": "Diceomancer.exe is not running."}

    target_pids = {int(p["Id"]) for p in procs}
    found_hwnd = wintypes.HWND(0)

    WNDENUMPROC = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)

    def enum_cb(hwnd, _):
        nonlocal found_hwnd
        if not user32.IsWindowVisible(hwnd):
            return True
        pid = wintypes.DWORD(0)
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        if pid.value in target_pids:
            rect = wintypes.RECT()
            user32.GetClientRect(hwnd, ctypes.byref(rect))
            if rect.right - rect.left >= 200 and rect.bottom - rect.top >= 150:
                found_hwnd = hwnd
                return False
        return True

    user32.EnumWindows(WNDENUMPROC(enum_cb), 0)
    if not found_hwnd:
        return {"ok": False, "error": "Visible Diceomancer game window not found (may be minimized or still starting)."}

    rect = wintypes.RECT()
    user32.GetWindowRect(found_hwnd, ctypes.byref(rect))
    width = rect.right - rect.left
    height = rect.bottom - rect.top
    if width <= 0 or height <= 0:
        return {"ok": False, "error": f"Invalid window dimensions: {width}x{height}"}

    hwnd_dc = user32.GetWindowDC(found_hwnd)
    mem_dc = gdi32.CreateCompatibleDC(hwnd_dc)
    bmp = gdi32.CreateCompatibleBitmap(hwnd_dc, width, height)
    old_bmp = gdi32.SelectObject(mem_dc, bmp)

    # PW_RENDERFULLCONTENT = 2 works for D3D/Unity windows on Win10/11
    ok_pw = user32.PrintWindow(found_hwnd, mem_dc, 2)
    if not ok_pw:
        gdi32.BitBlt(mem_dc, 0, 0, width, height, hwnd_dc, 0, 0, 0x00CC0020)

    class BITMAPINFOHEADER(ctypes.Structure):
        _fields_ = [
            ("biSize", wintypes.DWORD),
            ("biWidth", wintypes.LONG),
            ("biHeight", wintypes.LONG),
            ("biPlanes", wintypes.WORD),
            ("biBitCount", wintypes.WORD),
            ("biCompression", wintypes.DWORD),
            ("biSizeImage", wintypes.DWORD),
            ("biXPelsPerMeter", wintypes.LONG),
            ("biYPelsPerMeter", wintypes.LONG),
            ("biClrUsed", wintypes.DWORD),
            ("biClrImportant", wintypes.DWORD),
        ]

    bmi = BITMAPINFOHEADER()
    bmi.biSize = ctypes.sizeof(BITMAPINFOHEADER)
    bmi.biWidth = width
    bmi.biHeight = -height  # top-down DIB
    bmi.biPlanes = 1
    bmi.biBitCount = 24
    bmi.biCompression = 0  # BI_RGB

    stride = ((width * 3 + 3) // 4) * 4
    buf = ctypes.create_string_buffer(stride * height)
    gdi32.GetDIBits(mem_dc, bmp, 0, height, buf, ctypes.byref(bmi), 0)

    gdi32.SelectObject(mem_dc, old_bmp)
    gdi32.DeleteObject(bmp)
    gdi32.DeleteDC(mem_dc)
    user32.ReleaseDC(found_hwnd, hwnd_dc)

    # Convert padded BGR rows to packed RGB
    raw_bytes = buf.raw
    rgb = bytearray(width * height * 3)
    dst = 0
    for y in range(height):
        row_start = y * stride
        for x in range(width):
            i = row_start + x * 3
            rgb[dst] = raw_bytes[i + 2]
            rgb[dst + 1] = raw_bytes[i + 1]
            rgb[dst + 2] = raw_bytes[i]
            dst += 3

    SCREENSHOT_DIR.mkdir(parents=True, exist_ok=True)
    name = filename or f"diceomancer_{time.strftime('%Y%m%d_%H%M%S')}.png"
    if not name.lower().endswith(".png"):
        name += ".png"
    out_path = SCREENSHOT_DIR / name
    out_path.write_bytes(encode_png(width, height, bytes(rgb)))
    return {
        "ok": True,
        "path": str(out_path),
        "width": width,
        "height": height,
        "print_window_used": bool(ok_pw),
    }


# ---------------------------------------------------------------------------
# Tool Definitions & Dispatcher
# ---------------------------------------------------------------------------

TOOLS = [
    {
        "name": "game_status",
        "description": "Check whether Diceomancer.exe is running, whether the in-game ModTheDice Debug Bridge is reachable, and summarize recent BepInEx log errors. Works even if the game crashed.",
        "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False},
    },
    {
        "name": "launch_game",
        "description": "Launch Diceomancer.exe directly. Optionally waits until the in-game Debug Bridge becomes ready (or reports early crash/errors from BepInEx LogOutput.log).",
        "inputSchema": {
            "type": "object",
            "properties": {
                "wait_ready": {"type": "boolean", "description": "Wait for Debug Bridge /health to respond (default true)."},
                "timeout_seconds": {"type": "integer", "description": "Max seconds to wait (default 35)."},
                "restart_if_running": {"type": "boolean", "description": "Stop existing game process before launching (default false)."},
            },
            "additionalProperties": False,
        },
    },
    {
        "name": "stop_game",
        "description": "Stop running Diceomancer.exe process(es).",
        "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False},
    },
    {
        "name": "read_logs",
        "description": "Read BepInEx/LogOutput.log and/or Unity Player.log directly from disk (works even when the game crashes or fails to load mods).",
        "inputSchema": {
            "type": "object",
            "properties": {
                "source": {"type": "string", "enum": ["bepinex", "unity", "both"], "description": "Which log file to read (default bepinex)."},
                "tail": {"type": "integer", "description": "Number of lines from the end (default 120)."},
                "filter": {"type": "string", "description": "Optional case-insensitive regex or substring filter (e.g. 'Error|Warn|SampleMod')."},
            },
            "additionalProperties": False,
        },
    },
    {
        "name": "build_and_deploy",
        "description": "Build ModTheDice.sln and deploy ModTheDice.Core + SampleMod into the DICEOMANCER game directory via scripts/deploy.ps1.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "configuration": {"type": "string", "enum": ["Release", "Debug"], "description": "Build configuration (default Release)."},
                "restart_game": {"type": "boolean", "description": "If true, stop game before deploying and relaunch afterwards (default false)."},
            },
            "additionalProperties": False,
        },
    },
    {
        "name": "list_mod_files",
        "description": "Inspect deployed BepInEx/plugins, Mods/ directories, and vanilla vs modded save folders on disk.",
        "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False},
    },
    {
        "name": "capture_screenshot",
        "description": "Capture the live Diceomancer game window to a PNG file and return its absolute path so the agent can inspect rendered visuals.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "filename": {"type": "string", "description": "Optional PNG filename."},
            },
            "additionalProperties": False,
        },
    },
    {
        "name": "game_health",
        "description": "Query the in-game ModTheDice Debug Bridge (/health) for live scene, locale, Harmony patch counts, manager readiness, mod counts, and save isolation status.",
        "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False},
    },
    {
        "name": "game_console",
        "description": "Execute a ModTheDice developer console command inside the running game (e.g. 'status', 'card SampleDiceStrikeCard', 'relic SampleLuckyCharm', 'gold 500', 'list_cards Sample', 'reload_loc').",
        "inputSchema": {
            "type": "object",
            "properties": {
                "command": {"type": "string", "description": "Console command string to run."},
            },
            "required": ["command"],
            "additionalProperties": False,
        },
    },
    {
        "name": "inspect_cards",
        "description": "Query live CardDataManager memory for loaded cards (including localized names, rarity, colors, random pool status, and art availability).",
        "inputSchema": {
            "type": "object",
            "properties": {
                "filter": {"type": "string", "description": "Optional cardName substring filter."},
                "limit": {"type": "integer", "description": "Max items to return (default 50)."},
            },
            "additionalProperties": False,
        },
    },
    {
        "name": "inspect_relics",
        "description": "Query live RelicDataManager memory for loaded relics (including localized names, rarity, mainType, and icon availability).",
        "inputSchema": {
            "type": "object",
            "properties": {
                "filter": {"type": "string", "description": "Optional relicName substring filter."},
                "limit": {"type": "integer", "description": "Max items to return (default 50)."},
            },
            "additionalProperties": False,
        },
    },
    {
        "name": "inspect_battle",
        "description": "Query live run/battle state: scene, turn, gold, player's cards & RNumbers, relics, and enemies.",
        "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False},
    },
    {
        "name": "inspect_ui",
        "description": "List active Unity UI buttons (name, text label, interactable state) in the current scene.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "filter": {"type": "string", "description": "Optional button name/label filter."},
            },
            "additionalProperties": False,
        },
    },
    {
        "name": "click_ui",
        "description": "Click an active interactable Unity UI button by text label or GameObject name.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "target": {"type": "string", "description": "Button text or GameObject name substring."},
            },
            "required": ["target"],
            "additionalProperties": False,
        },
    },
]


def call_tool(name: str, args: Dict[str, Any]) -> Dict[str, Any]:
    if name == "game_status":
        procs = get_game_processes()
        ok_b, health = bridge_request("GET", "/health", timeout=2.0)
        bep_log = read_tail_lines(GAME_DIR / "BepInEx" / "LogOutput.log", tail=25, pattern="Error|Warning|Exception|ModTheDice")
        return {
            "running": len(procs) > 0,
            "processes": procs,
            "bridge_reachable": ok_b,
            "bridge_health": health if ok_b else None,
            "recent_bepinex_highlights": bep_log,
        }

    if name == "stop_game":
        procs = get_game_processes()
        if not procs:
            return {"ok": True, "stopped": 0, "message": "Diceomancer.exe was not running."}
        subprocess.run(["taskkill", "/F", "/IM", "Diceomancer.exe"], capture_output=True, text=True, timeout=10)
        time.sleep(1.0)
        remaining = get_game_processes()
        return {"ok": len(remaining) == 0, "stopped": len(procs), "remaining": remaining}

    if name == "launch_game":
        wait_ready = bool(args.get("wait_ready", True))
        timeout_s = int(args.get("timeout_seconds", 35))
        restart = bool(args.get("restart_if_running", False))

        if restart and get_game_processes():
            call_tool("stop_game", {})

        exe = GAME_DIR / "Diceomancer.exe"
        if not exe.exists():
            return {"ok": False, "error": f"Executable not found: {exe}"}

        if not get_game_processes():
            steam_appid = os.environ.get("MODTHEDICE_STEAM_APPID", "2501600").strip()
            if steam_appid:
                os.startfile(f"steam://rungameid/{steam_appid}")
            else:
                subprocess.Popen([str(exe)], cwd=str(GAME_DIR), creationflags=0x00000010)

        if not wait_ready:
            return {"ok": True, "launched": True, "waited": False}

        deadline = time.time() + timeout_s
        stable_hits = 0
        last_health = None
        while time.time() < deadline:
            procs = get_game_processes()
            fatal = [p for p in procs if "fatal" in str(p.get("MainWindowTitle", "")).lower()]
            if fatal:
                return {
                    "ok": False,
                    "fatal_error_dialog": True,
                    "processes": procs,
                    "bepinex_log": read_tail_lines(GAME_DIR / "BepInEx" / "LogOutput.log", tail=80),
                }

            ok_b, health = bridge_request("GET", "/health", timeout=1.5)
            if ok_b and health.get("ok"):
                last_health = health
                scene = str(health.get("scene", ""))
                # Wait until Main Menu / gameplay scene is active and bridge survives SplashScreen/Steam restart
                if scene and scene.lower() not in ("boot", "splashscreen"):
                    stable_hits += 1
                    if stable_hits >= 2:
                        return {
                            "ok": True,
                            "bridge_ready": True,
                            "health": last_health,
                            "bepinex_log": read_tail_lines(GAME_DIR / "BepInEx" / "LogOutput.log", tail=40),
                        }
            else:
                stable_hits = 0
            time.sleep(1.0)

        return {
            "ok": False,
            "error": f"Timed out after {timeout_s}s waiting for Debug Bridge on port {BRIDGE_PORT}.",
            "processes": get_game_processes(),
            "bepinex_log": read_tail_lines(GAME_DIR / "BepInEx" / "LogOutput.log", tail=80),
        }

    if name == "read_logs":
        source = args.get("source", "bepinex")
        tail = int(args.get("tail", 120))
        flt = str(args.get("filter", ""))
        result: Dict[str, Any] = {}
        if source in ("bepinex", "both"):
            result["bepinex"] = read_tail_lines(GAME_DIR / "BepInEx" / "LogOutput.log", tail=tail, pattern=flt)
        if source in ("unity", "both"):
            pl = find_unity_player_log()
            result["unity"] = read_tail_lines(pl, tail=tail, pattern=flt) if pl else {"exists": False, "error": "Unity Player.log not found"}
        return result

    if name == "build_and_deploy":
        cfg = str(args.get("configuration", "Release"))
        restart = bool(args.get("restart_game", False))
        was_running = len(get_game_processes()) > 0
        if restart or was_running:
            call_tool("stop_game", {})

        script = REPO_DIR / "scripts" / "deploy.ps1"
        res = subprocess.run(
            ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(script), "-Configuration", cfg, "-GameDir", str(GAME_DIR)],
            capture_output=True, text=True, timeout=120
        )
        out: Dict[str, Any] = {
            "ok": res.returncode == 0,
            "exit_code": res.returncode,
            "stdout": res.stdout[-4000:] if res.stdout else "",
            "stderr": res.stderr[-2000:] if res.stderr else "",
        }
        if res.returncode == 0 and restart:
            out["launch"] = call_tool("launch_game", {"wait_ready": True, "timeout_seconds": 35})
        return out

    if name == "list_mod_files":
        plugins_dir = GAME_DIR / "BepInEx" / "plugins"
        mods_dir = GAME_DIR / "Mods"
        save_root = find_save_root()
        return {
            "game_dir": str(GAME_DIR),
            "bepinex_installed": (GAME_DIR / "winhttp.dll").exists(),
            "plugins": [str(p.relative_to(plugins_dir)) for p in plugins_dir.rglob("*") if p.is_file()] if plugins_dir.exists() else [],
            "mods": [str(p.relative_to(mods_dir)) for p in mods_dir.rglob("*") if p.is_file()] if mods_dir.exists() else [],
            "save_root": str(save_root) if save_root else None,
            "vanilla_saves": [p.name for p in (save_root / "FULLVERSAVE").glob("*")] if save_root and (save_root / "FULLVERSAVE").exists() else [],
            "modded_saves": [p.name for p in (save_root / "MODDED_FULLVERSAVE").glob("*")] if save_root and (save_root / "MODDED_FULLVERSAVE").exists() else [],
        }

    if name == "capture_screenshot":
        return capture_game_window_png(args.get("filename"))

    # ---- Layer 2: In-game Bridge Tools ----
    if name == "game_health":
        _, data = bridge_request("GET", "/health")
        return data

    if name == "game_console":
        _, data = bridge_request("POST", "/console", body={"command": args.get("command", "")}, timeout=8.0)
        return data

    if name == "inspect_cards":
        _, data = bridge_request("GET", "/inspect/cards", query={"filter": args.get("filter", ""), "limit": args.get("limit", 50)})
        return data

    if name == "inspect_relics":
        _, data = bridge_request("GET", "/inspect/relics", query={"filter": args.get("filter", ""), "limit": args.get("limit", 50)})
        return data

    if name == "inspect_battle":
        _, data = bridge_request("GET", "/inspect/battle")
        return data

    if name == "inspect_ui":
        _, data = bridge_request("GET", "/inspect/ui", query={"filter": args.get("filter", "")})
        return data

    if name == "click_ui":
        _, data = bridge_request("POST", "/action/click_ui", body={"target": args.get("target", "")}, timeout=8.0)
        return data

    return {"ok": False, "error": f"Unknown tool: {name}"}


# ---------------------------------------------------------------------------
# MCP Stdio JSON-RPC 2.0 Loop
# ---------------------------------------------------------------------------

def send_message(msg: Dict[str, Any]) -> None:
    line = json.dumps(msg, ensure_ascii=False)
    sys.stdout.write(line + "\n")
    sys.stdout.flush()


def handle_request(req: Dict[str, Any]) -> Optional[Dict[str, Any]]:
    req_id = req.get("id")
    method = req.get("method", "")
    params = req.get("params") or {}

    if method == "notifications/initialized" or method.startswith("notifications/"):
        return None

    if method == "initialize":
        proto = params.get("protocolVersion") or "2024-11-05"
        return {
            "jsonrpc": "2.0",
            "id": req_id,
            "result": {
                "protocolVersion": proto,
                "capabilities": {"tools": {}},
                "serverInfo": SERVER_INFO,
            },
        }

    if method == "ping":
        return {"jsonrpc": "2.0", "id": req_id, "result": {}}

    if method == "tools/list":
        return {"jsonrpc": "2.0", "id": req_id, "result": {"tools": TOOLS}}

    if method == "tools/call":
        tool_name = params.get("name", "")
        tool_args = params.get("arguments") or {}
        try:
            payload = call_tool(tool_name, tool_args)
            return {
                "jsonrpc": "2.0",
                "id": req_id,
                "result": {
                    "content": [{"type": "text", "text": json.dumps(payload, ensure_ascii=False, indent=2)}],
                    "isError": False,
                },
            }
        except Exception as ex:
            return {
                "jsonrpc": "2.0",
                "id": req_id,
                "result": {
                    "content": [{"type": "text", "text": json.dumps({"ok": False, "error": str(ex)}, ensure_ascii=False)}],
                    "isError": True,
                },
            }

    return {
        "jsonrpc": "2.0",
        "id": req_id,
        "error": {"code": -32601, "message": f"Method not found: {method}"},
    }


def main() -> None:
    # Ensure UTF-8 stdio on Windows
    if hasattr(sys.stdin, "reconfigure"):
        sys.stdin.reconfigure(encoding="utf-8")
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")

    # Quick self-test mode: python modthedice_mcp.py --selftest
    if "--selftest" in sys.argv:
        print(json.dumps(call_tool("game_status", {}), ensure_ascii=False, indent=2))
        return

    for raw_line in sys.stdin:
        line = raw_line.strip()
        if not line:
            continue
        try:
            req = json.loads(line)
        except json.JSONDecodeError as ex:
            send_message({"jsonrpc": "2.0", "id": None, "error": {"code": -32700, "message": str(ex)}})
            continue
        resp = handle_request(req)
        if resp is not None:
            send_message(resp)


if __name__ == "__main__":
    main()
