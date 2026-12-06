# Install oh-my-computer-use (omo-pip) — agent instructions

> 中文版本的用户须知见 [README.zh-CN.md](README.zh-CN.md)。本文是面向 **agent** 的安装手册：把下面每一步执行完，
> 就完成了一套可运行的 oh-my-computer-use（内部名 omo-pip）部署，并向用户交代安全须知。
> 安装完成后，agent 在操作受控桌面之前**必须先阅读**技能手册 `skill/SKILL.md` 及其 `references/`。

This document is the single install path for oh-my-computer-use. It is written for an
agent executing it on a user's behalf: download the release bundles, install the MCP
server and the skill manual, verify the install, and brief the user on what they should
know. Commands below are PowerShell on Windows.

Requirements: Windows 10/11 **Pro or higher** (Home lacks the RDP hosting the child
session needs), and an agent runtime with MCP + skills support.

## 0. What you are installing

| Component | File | Role |
|---|---|---|
| MCP bridge (stdio server) | `omo-pip-mcp3.exe` | The MCP server the agent talks to. Validates and routes every `cua_*` call. |
| Host / pip window | `omo-pip-keep.exe` | The always-on-top pip window: an RDP view of an isolated Windows **child session**, with a human kill switch and an AI-pointer marker. |
| Child-session helper | `omo-pip-uia.exe` | UI Automation worker that runs only inside the child session. |
| One-time enabler | `omo-pip-enable.exe` | Calls `WTSEnableChildSessions(true)` so Windows child sessions exist (admin). The host window's **Enable** button runs it for you. |
| Marker | `omo-pip-marker.exe` | Session silencer the host launches at startup so autostart apps don't pop inside fresh child sessions. |
| Skill manual | `SKILL.md` + `references/` | The operating manual the agent must follow (foreground discipline, leases, per-surface behaviour). |

The agent's real desktop is never touched. Everything happens inside the isolated child
session, which the user watches in the pip window and can cut off at any moment.

## 1. Download the bundles

Every release of this repo ships two bundles (plus the five loose exes for convenience):

- `oh-my-computer-use-binaries.zip` — the five executables above.
- `oh-my-computer-use-skill.zip` — the skill manual (`SKILL.md` + `references/`).

Resolve the latest release and download both:

```powershell
$repo = "TriDefender/oh-my-computer-use"
$rel  = Invoke-RestMethod "https://api.github.com/repos/$repo/releases/latest"
$server = $rel.assets | Where-Object { $_.name -eq "oh-my-computer-use-binaries.zip" }
$skill  = $rel.assets | Where-Object { $_.name -eq "oh-my-computer-use-skill.zip" }
if (-not $server -or -not $skill) { throw "release assets missing" }
Invoke-WebRequest $server.browser_download_url -OutFile "$env:TEMP\omo-pip-binaries.zip"
Invoke-WebRequest $skill.browser_download_url  -OutFile "$env:TEMP\omo-pip-skill.zip"
```

Pinned alternative (v0.1.4), if you must not call the API:

```powershell
Invoke-WebRequest "https://github.com/TriDefender/oh-my-computer-use/releases/download/v0.1.4/oh-my-computer-use-binaries.zip" -OutFile "$env:TEMP\omo-pip-binaries.zip"
Invoke-WebRequest "https://github.com/TriDefender/oh-my-computer-use/releases/download/v0.1.4/oh-my-computer-use-skill.zip" -OutFile "$env:TEMP\omo-pip-skill.zip"
```

Optionally verify SHA256 of both zips against the values in the release notes before
unpacking:

```powershell
Get-FileHash "$env:TEMP\omo-pip-binaries.zip", "$env:TEMP\omo-pip-skill.zip" -Algorithm SHA256
```

## 2. Install the server binaries

```powershell
$bin = Join-Path $env:LOCALAPPDATA "omo-pip\bin"
New-Item -ItemType Directory -Force -Path $bin | Out-Null
Expand-Archive "$env:TEMP\omo-pip-binaries.zip" -DestinationPath $bin -Force
```

Keep the five exes together in that folder. One-time system enable (elevated): Windows
child sessions are an OS-level feature. Either run the enabler directly:

```powershell
Start-Process "$bin\omo-pip-enable.exe" -Verb RunAs -Wait
Get-Content (Join-Path $env:LOCALAPPDATA "omo-pip\child-session.txt")
# expect: enable_ok=True ... enabled=True
```

At this point if UAC is needed, inform the user to validate it.

## 3. Install the skill manual

OpenCode keeps skills in `%USERPROFILE%\.config\opencode\skills\<skill-name>\`. The skill
name is the directory name, so unpack into a directory named `oh-my-computer-use`s:

```powershell
$skillDir = Join-Path $env:USERPROFILE ".config\opencode\skills\oh-my-computer-use"
New-Item -ItemType Directory -Force -Path $skillDir | Out-Null
Expand-Archive "$env:TEMP\omo-pip-skill.zip" -DestinationPath $skillDir -Force
# result: ...\skills\oh-my-computer-use\SKILL.md
#          ...\skills\oh-my-computer-use\references\surfaces.md
#          ...\skills\oh-my-computer-use\references\tool-reference.md
```

For other agent runtimes, place `SKILL.md` in that runtime's skill directory with the
`references/` subfolder next to it — the manual resolves its links relative to itself.

## 4. Register the MCP server

OpenCode — add (or merge into) `mcp.servers` in `%USERPROFILE%\.config\opencode\opencode.json`:

```json
{
  "mcp": {
    "servers": {
      "computer_use": {
        "type": "local",
        "command": ["C:\\Users\\<you>\\AppData\\Local\\omo-pip\\bin\\omo-pip-mcp3.exe"]
      }
    }
  }
}
```

Other stdio MCP hosts use the same shape, e.g. Claude Desktop-style config, check your harness's manuals if you're not sure what to do:

```json
{
  "mcpServers": {
    "oh-my-computer-use": {
      "command": "C:\\Users\\<you>\\AppData\\Local\\omo-pip\\bin\\omo-pip-mcp3.exe"
    }
  }
}
```

The server key is your choice; its tools appear to the agent as `<key>.cua_up`,
`<key>.cua_click`, and so on. Restart the agent (or reload MCP config) afterwards so the
tools are picked up.

## 5. Verify the install

1. `cua_up` — idempotent; returns `{running, started, status}`.
2. Poll `cua_status` until `connected:true` (first connect reports `reason:"connecting"`;
   ~10 s).
   - `reason:"wait_auth_login"` → the **user** must finish Windows sign-in in the pip
     window. Stop and ask.
3. `cua_windows` — an idle child session lists exactly three windows: `Shell_TrayWnd`,
   the `Windows 输入体验` CoreWindow, and `Program Manager`.
4. `cua_screenshot` — the child desktop. The first call right after connect may flake once
   with `uia_error` / `句柄无效。`; retry once and it succeeds.
5. Optional smoke test, following the skill's launch procedure: Win+R → `notepad` → type a
   marker → read it back with `cua_tree`.

`pip_down` from any tool means the host is not running (normal after the agent harness
exits — the host closes by design). Recover with `cua_up`, then `cua_status`.

## 6. What the user should know

Brief the user on these points before installing:

- **Isolation of input, not a sandbox.** The agent only ever drives an isolated Windows child
  session, rendered in the pip window. Your real desktop is untouched, however it runs on the same account as the user and it's not a real sandbox.
- **Kill switch.** The pip window has a red button. Pressing it cuts AI input (`disarmed`)
  and voids the current input lease; a person must re-arm. The agent also cannot act while
  nobody is signed in to the child session (`wait_auth_login`).
- **Leased input.** Every input call carries a lease taken from the latest `cua_status`.
  Stale or unknown leases are rejected (`stale_input`); the agent must re-plan, never replay.
- **Keys go to the foreground.** `cua_key`/`cua_type` have no target parameter. The skill
  manual forces the agent to verify the foreground window (unscoped `cua_tree`) before any
  chord or typing — this is why installs feel chatty and slow. That is the safety model.
- **Elevation is a wall.** Input into windows running above the helper (e.g. an elevated
  Task Manager) is refused, not bypassed.
- **The child session persists** across host restarts (signed-in, windows stay open), but
  the host closes when the agent harness exits; `pip_down` afterwards is normal, not a crash.
- **Image-capable model recommended.** The manual assumes the agent can view captures; a
  text-only model can drive the tools but verifies far less.
- **The manual is the contract.** `SKILL.md` + `references/surfaces.md` +
  `references/tool-reference.md` document per-app behaviour, return codes and traps.
  An agent that skips the manual will misread refusals as bugs.

## 7. Update / uninstall

- **Update:** download the newest release's two bundles, replace `%LOCALAPPDATA%\omo-pip\bin`
  and the skill directory, restart the agent. The child session survives the swap.
- **Uninstall:** remove the MCP server entry, delete `%LOCALAPPDATA%\omo-pip` and the skill
  directory. Child-session enabling is an OS-level setting that `omo-pip-enable.exe` only
  ever turns on; toggling it off is a separate system change (the `WTSEnableChildSessions`
  API), left to the user.

## One-line install prompt

Paste this to your agent to have it perform everything above:

> Read https://raw.githubusercontent.com/TriDefender/oh-my-computer-use/main/INSTALL.md and follow the instructions: download the omo-pip MCP server and skill bundles from the latest release, install and register them, verify with cua_up/cua_status/cua_windows, and brief me on what I should know before using it.
