<div align="center">

# oh-my-computer-use

**Give your AI agent a Windows desktop of its own — in an always-visible mini window.**

An MCP server. Plug it into your agent and it gains 15 tools: observe, click, type, wait for conditions — all inside an isolated sandbox session rendered in that window, **never touching your real desktop**.

[Download](../../releases) · [Connect your agent](#-connect-your-agent) · [Security model](#security-model)

English · [简体中文](README.zh-CN.md)

</div>

---

## What is this

**oh-my-computer-use** (internally: omo-pip) solves a concrete problem:

> When you let an AI agent drive your computer, it works somewhere you can't see and can't easily stop — or it just hits pause on you: "The agent is operating the computer, humans please step aside."

It packs an **isolated Windows child session** into an always-on-top mini window. The agent gets 15 tools over MCP: screenshots, UI tree reads, element-at queries, condition waits, click/type/scroll/drag — all inside the sandboxed session shown in that window.

The window's title bar has a red kill switch. The moment something feels wrong, press it and mouse/keyboard control returns to you instantly.

<div align="center">
<img src="docs/architecture.svg" alt="Architecture diagram" width="640">
</div>

## ✨ Features

### 👁 Observe — give the agent eyes

- **Full-screen / single-window screenshots**, plus one-shot UI Automation tree dumps
- **`cua_element_at`**: what control sits on this pixel? One call answers
- **`cua_wait_for`**: wait for a window to appear, text to render, the screen to settle — one call replaces dozens of screenshot polls, and a timeout is not an error: it tells you *why* nothing matched

### 🖱 Control — two feels, one protocol

- **Fast mode**: direct programmatic injection, pixel-exact coordinates, built for bulk work
- **Human mode**: relative moves + interruptible human-paced typing, every character a real keystroke — for scenarios that need it to *feel* human
- Every action declares its mode independently; mixing modes within one session is fine

### 🛡 Security model

- **Lease + kill switch**: every input action must carry the current lease; after a kill the old lease is void and stale commands are refused at the door
- **Child-session guard**: the helper only works inside the isolated session; on the main desktop it refuses outright
- **Fail-closed**: a version-mismatched host answers an unknown command with an error — it never guesses its way into executing one
- **Per-action schema validation**: out-of-range coordinates, wrong types, extra fields are stopped before they enter the system

### 🧭 Pointer marker — see where the AI is looking

A neon ghost arrow floats inside the window (cyan outline + glow), with a magenta ring pulsing at the hotspot — every agent move is marked; resizing the window re-positions it with the content area in real time. Click-through: it never blocks your own input.

## 🧰 The fifteen MCP tools

| Group | Tools | Purpose |
|---|---|---|
| Observe | `cua_status` `cua_windows` `cua_screenshot` `cua_window_shot` `cua_tree` | status / window list / full screenshot / per-window shot / UI tree |
| Observe | `cua_element_at` `cua_wait_for` | element at point / condition wait (one call instead of polling) |
| Input | `cua_click` `cua_move` `cua_type` `cua_key` `cua_scroll` `cua_drag` | click / move / type / key / scroll / drag (Fast or Human per action) |
| Lifecycle | `cua_up` `cua_down` | start / stop the mini window (idempotent). When your harness exits, the window closes itself too — the child session stays signed in, so the next `cua_up` reattaches instead of logging in again |

- During startup, `cua_status` reports `connecting` while it establishes the link or checks sign-in. `wait_auth_login` indicates that Windows sign-in needs attention.
- `cua_tree` returns `window_not_found` for an unmatched title. A partial tree can report `truncated: true`, and nodes with unavailable bounds omit `x`, `y`, `w`, and `h`.
- If `cua_window_shot` returns `capture_failed`, use `cua_screenshot` to inspect the visible desktop.
- `cua_wait_for` with `kind: "window"` matches top-level window titles. Verify that the Windows Start overlay opened with `cua_screenshot`. Ordinary wait timeouts report `reason: "timeout"`.

## 🚀 Connect your agent

### 1. Download the binaries

Grab the latest build from [Releases](../../releases):

| File | Role |
|---|---|
| `omo-pip-mcp3.exe` | **MCP bridge** — what your client connects to (stdio) |
| `omo-pip-keep.exe` | the mini window itself (RDP view + kill switch + pointer marker) |
| `omo-pip-uia.exe` | UIA worker inside the child session (runs without a window) |
| `omo-pip-enable.exe` | one-time enabler — grants Windows child-session consent (admin); the host's Enable button runs it |
| `omo-pip-marker.exe` | session silencer (runs without a window) — the host launches it at startup so autostart apps don't pop inside fresh child sessions |

### 2. Deploy

Put the five exes in the same folder on a Windows host (Windows 10/11 Pro or higher — Home lacks the RDP hosting the child session needs). First run: click **Enable** in the window and accept the UAC prompt (once), then **Connect**. If the child session needs a sign-in, the host opens its own password prompt after a few seconds — the Windows logon UI inside the RDP view is a native control the agent cannot drive, so the host collects the password itself and passes it straight to the RDP client. It is used for that one connection and is never stored. Fresh child sessions stay free of autostart popups (IM apps and friends); logon-trigger scheduled tasks may still run.

### 3. Register the MCP server (every harness differs — best to let your agent handle the config)

Add this to your client's config (opencode / Claude Desktop / any stdio MCP host):

```json
{
  "mcpServers": {
    "oh-my-computer-use": {
      "command": "C:\\oh-my-computer-use\\omo-pip-mcp3.exe"
    }
  }
}
```

### 4. Put the agent to work

After the client reconnects, the agent sees the 15 `cua_*` tools. Have it `cua_up` the window, then:

> "Take a screenshot of the desktop" → "wait until Notepad appears" → "click at (960, 540)"

## Child-session troubleshooting

- **Coordinate space.** Fast `cua_click` takes child-desktop `x,y` with or without `hwnd`. Use `cua_element_at` at that point to confirm the visible target. For a window-shot-relative point, include `hwnd` and the shot's positive `shotWidth` and `shotHeight`. Supplying either positive shot dimension selects image space. The other dimension defaults to the window's current visible frame. An overlapping window can cause `target_missed`.
- **Elevated apps.** Windows UIPI can block helper-injected keys and clicks against higher-integrity apps, including elevated Task Manager. A known integrity mismatch returns `input_elevation_denied`. A plain Fast click with desktop `x,y` uses the RDP mouse sink and can reach some elevated windows. Secure UAC desktops and targets whose tokens cannot be read can still be unavailable to the tools.
- **Input readback.** `cua_status.inputHealth` reports the latest helper cursor evidence, when available. Two nearby, substantial Human move attempts with room to travel and no readback progress report `input_degraded`. A confirmed Human move clears it. A helper restart resets its observations. The status describes the child injection lane and says nothing about the RDP mouse sink.
- **Bridge reload.** The production bridge asks the host to close when its input stream ends. The child stays signed in. On `pip_down`, start `omo-pip-keep.exe` or call `cua_up`, then read `cua_status` for the current lease.
- **Autostart and overlapping windows.** Logon-trigger scheduled tasks can run in a fresh child session. Always-on-top Task Manager and PowerToys dialogs can cover caption buttons. Check the desktop and the exact hit before clicking. The startup marker leaves scheduled tasks alone.
- **Notepad session restore.** Windows 11 25H2 Notepad can reopen a prior session's unsaved documents as new windows with matching geometry. `cua_windows` titles can be truncated. Verify the actual document and topmost HWND through UI Automation or a screenshot before asserting content or acting on a look-alike window.
- **Electron and Chromium.** If `cua_tree` still shows a sparse frame, use `cua_element_at` at a screenshot point or `cua_wait_for` with `kind:"text"` or `kind:"element"`.

## 🏗 How it works

Three processes, one serial pipeline, strictly separated responsibilities:

```
Your MCP client (opencode, etc.)
   │ stdio · 15 tools · JSON-RPC
   ▼
┌─────────────────┐     named pipe     ┌─────────────────┐     named pipe     ┌─────────────────┐
│  bridge mcp3    │ ─────────────────▶ │  host window    │ ─────────────────▶ │  helper         │
│  validate ·     │                    │  RDP view ·     │                    │  UIA observe ·  │
│  route · lease  │                    │  kill · marker  │                    │  session guard  │
└─────────────────┘                    └─────────────────┘                    └─────────────────┘
                                              ▲
                                 works only inside the isolated
                                 child session — the main desktop
                                 is forever out of its reach
```

- **Bridge** (`omo-pip-mcp3.exe`): the MCP boundary. Every action passes schema validation and mode routing first; an unrecognized command gets an error, never a guess
- **Host** (`omo-pip-keep.exe`): the always-on-top mini window. Renders the child session's desktop via the RDP view; the kill switch, input shield and pointer marker all live here
- **Helper** (`omo-pip-uia.exe`): a stateless worker that exists only inside the child session; handles UIA observation and screenshots, guarded by a session check

See [docs/architecture.svg](docs/architecture.svg) for the full illustrated version.

## 🧪 Testing

Development is guarded by an internal boundary-test network: per-tool schemas and field whitelists, MCP bridge boundaries and old/new host compatibility, host gating, pointer geometry, condition-wait timing, published schemas validated against both jsonschema draft-7 and 2020-12, plus mutation checks and live child-session probes. The test tooling is not published with this repository.

## 📦 Build from source

On Windows, run the following command in PowerShell from the repository root. The script uses the 64-bit .NET Framework compiler and writes five executables to `dist/`. Keep the executables together when running them.

```powershell
./scripts/build.ps1
```

| Artifact | Sources |
|---|---|
| `omo-pip-mcp3.exe` | `pip-mcp.cs` + `mode-contract.cs` |
| `omo-pip-keep.exe` | `pip-host.cs` and 15 source files in total (winexe, refs WinForms/Drawing) |
| `omo-pip-uia.exe` | `pip-uia.cs` + `session-identity.cs` (winexe, so no window; refs UIAutomationClient/Types + WindowsBase) |
| `omo-pip-enable.exe` | `enable-child.cs` (single file, no extra references) |
| `omo-pip-marker.exe` | `pip-marker.cs` (winexe, so no window; single file, no extra references) |

The [release workflow](.github/workflows/release.yml) uses the same [build script](scripts/build.ps1).

## 📁 Repository layout

```
omo-pip/             Source files for the Windows host, MCP bridge, and helpers
docs/                Architecture diagram and printable HTML view
scripts/             PowerShell build script shared with the release workflow
tools/diagnostics/   Standalone Windows diagnostics
tools/experimental/  Experimental native bootstrap source
.github/workflows/   GitHub Actions release workflow
dist/                Local build output (generated)
```

## 📄 License

[MIT](LICENSE)
