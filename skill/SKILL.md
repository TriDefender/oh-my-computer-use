---
name: oh-my-computer-use
description: Operate the isolated Windows child session through the oh-my-computer-use MCP (omo-pip). Use when observing or controlling the PiP desktop with cua_* tools, starting the host, or diagnosing input refusals.
---

# oh-my-computer-use (omo-pip) — operating manual

You are driving an isolated Windows **child session** through the `cua_*` tools of the **oh-my-computer-use** MCP server (internal name **omo-pip**). The session is rendered inside an always-on-top **pip window**. The person's real desktop is never touched. This manual tells you what that window is, why input gets refused, and what to do about it.

Note: If you cannot view images, request the user to switch to an image capable model before starting. You can always navigate through DOM resources but it would be less effective than performing an actual capture.

## What this is

Three processes over named pipes:

- **Bridge** (`omo-pip-mcp3.exe`) — the stdio MCP server you talk to. It validates and routes every call.
- **Host** (`omo-pip-keep.exe`) — the pip window itself: an RDP view of the child session, with a red kill switch a person can press and a pointer marker showing where you are.
- **Helper** (`omo-pip-uia.exe`) — a UI Automation worker that runs only inside the child session.

Facts that change how you behave:

- The child session **persists**: it stays signed in and its windows stay open across host restarts.
- When your harness exits, the host closes **by design**. The first tool call afterwards answers `pip_down` — that is normal; call `cua_up`.

## The five rules that prevent damage

1. **It is a sandbox, not the person's desktop.** Everything the tools do happens inside the isolated child session. The person watches the pip window and can press the red kill switch at any moment — that cuts AI input (`disarmed`) and voids the lease.
2. **Every input call carries the current `lease`**, taken from the most recent `cua_status` result. The lease changes on cut/resume and on every pip restart. On `stale_input`: call `cua_status` again and re-plan — never resend the old command.
3. **`cua_key` and `cua_type` have no target parameter.** They always go to whatever window is in the foreground, and Fast mode performs no focus verification at all. Before any chord or typing: call `cua_tree` without `hwnd` or `title` and confirm the foreground window is the one you mean. If no foreground window can be verified, bring the intended window forward and check again before sending keys. Never send Enter, and never type, blind.
4. **`ok:true` proves injection, not effect.** Fast `Alt+F4` on WinUI 3 apps (Windows 11 Notepad, Paint) answers ok and closes nothing. After any key that should change state, verify in `cua_windows`, `cua_tree`, or a screenshot.
5. **Coordinates are native child-desktop pixels** — the same space as `cua_screenshot`. Image-relative coordinates work only when the click also passes `hwnd` and a positive `shotWidth`/`shotHeight`.

## Startup

1. Call `cua_up`. It is idempotent and returns `{running, started, status}` — `running:true, started:false` when already up.
2. If `status.connected` is `false`, read `status.reason`:
   - `connecting` — link or sign-in still being established. Wait, then poll `cua_status`.
   - `wait_auth_login` — a person must finish Windows sign-in in the pip window. Stop and ask the person.

   If `cua_up` itself answers `host_missing`, `host_exited` or `host_start_timeout`, the pip window could not start.
3. Call `cua_status`; read `connected`, `armed`, `lease`. Every input tool requires `lease`.
4. The first `cua_screenshot` right after a connect can fail once with `{"ok":false,"code":"uia_error","message":"句柄无效。"}` ("handle is invalid"). Retry once.
5. While working, any tool may answer `{"ok":false,"code":"pip_down",...}`. That is a normal, documented answer, not a crash: call `cua_up`, then `cua_status` for the fresh lease.
6. After any `cua_up`, kill-switch press, or `stale_input`: call `cua_status` again, use the new lease, and re-plan. Never resend the old command.

## Observing

Cheapest first: `cua_windows`. Then the targeted reads. `cua_screenshot` only when the others cannot see the target.

| Tool | Gives | Watch out |
|---|---|---|
| `cua_windows` | Visible top-level windows of the child session (`hwnd`, `title`, `class`, `process`, `x/y/w/h`) | Titles can be truncated; a leftover UWP `CoreWindow` (e.g. 设置/Settings) can outlive its window — confirm with a screenshot before acting on a surprising entry |
| `cua_screenshot` | The whole child desktop at native pixels — what is actually on top (z-order) | Maximized windows cover others; bring the target forward before probing points that may be covered |
| `cua_window_shot {hwnd\|title}` | One window at native pixels, captured from the window itself — works even when covered | `capture_failed` on windows it cannot capture (e.g. elevated): use `cua_screenshot` |
| `cua_tree {hwnd\|title, depth}` | UI Automation tree; default `depth` 3, max 6, capped at 160 nodes (`truncated:true` when cut) | Omit both `hwnd` and `title` to read the foreground window — use that as the foreground check |
| `cua_element_at {x,y}` | The UIA control under one desktop point, plus the top-level window under it | Can answer `found:true, name:null` on swatches/icons that carry no Name |
| `cua_wait_for {kind:...}` | Wait for `kind:"window"/"text"/"element"/"stable"` — one call instead of polling | A timeout is a normal answer, not proof of absence; the Start menu is a shell overlay — verify it with `cua_screenshot` |

Entries that are not apps: `Shell_TrayWnd` (the taskbar), `Windows.UI.Core.CoreWindow` "Windows 输入体验" (the text-input host — full-screen sized but invisible) and `Progman` "Program Manager" (the desktop itself). A child session with nothing open lists exactly these three.

`cua_wait_for` specifics: `text` and `element` match UIA Name / AutomationId substrings, case-insensitively. `absent:true` inverts the wait — it is satisfied when the target is gone. A timeout returns `ok:true, satisfied:false, timedOut:true, reason:"timeout"`, not an error.

## Acting

**Clicking**

- Coordinates are native child-desktop pixels, the same space as `cua_screenshot`.
- `cua_click {x, y, hwnd, lease}` — `hwnd` verifies the hit belongs to that window; a covered or moved target answers `target_missed`.
- `cua_click {x, y, lease}` without `hwnd` goes through the RDP mouse sink and can reach elevated windows. Check the hit point on a fresh desktop capture because the tool does not verify window ownership.
- To click a point measured on a `cua_window_shot` image, pass `hwnd` plus a positive `shotWidth`/`shotHeight` from that shot.

**Keys and typing — foreground discipline**

- `cua_key` and `cua_type` have no target; Fast mode does no focus verification. Before any chord or typing: call `cua_tree` without `hwnd` or `title` and confirm the foreground window. Never send Enter or type blind.
- After anything closes, the foreground moves to some other window asynchronously — often the desktop. Re-read the foreground before the next key or typing. `cua_wait_for {kind:"window", title:..., absent:true}` waits for a close to finish.

**Closing windows**

- Fast `Alt+F4` (`cua_key {vk:115, alt:true, lease}`) closes classic Win32 windows (Explorer, dialogs, the Run dialog) but is a SILENT NO-OP on WinUI 3 apps — Windows 11 Notepad and Paint: it answers `{"ok":true,"result":{"vk":115}}` and nothing happens. For those, use `mode:"human"` on the same chord, or click the caption close button with a plain `cua_click`.
- A Human-mode chord re-verifies focus before every press and returns a receipt. `{"ok":false,"code":"focus_changed","released":[115,18],"unreleased":[]}` right after a close is the normal honest answer — the window vanished mid-chord and the held keys were released. Check `cua_windows` for the actual result. `focus_unverified` means focus could not be confirmed; nothing was sent.
- With the desktop in front, `Alt+F4` can open the 关闭 Windows (Shut Down Windows) dialog — it may have sign-out selected and the confirm button focused. Verify the dialog is still in front before dismissing it with Esc (`cua_key {vk:27, lease}`). Confirm it is gone.
- `ok:true` from a key call proves only that keys were injected — check `cua_windows`.

**Launching an app**

1. Verify the foreground with unscoped `cua_tree`. If needed, bring a known window forward and verify it. Send Win+R with `cua_key {vk:82, win:true, lease}`.
2. Verify the Run dialog (`#32770`, "运行" / "Run") is in front with unscoped `cua_tree`.
3. `cua_type {text:"notepad", lease}`.
4. Recheck the foreground and confirm the Run dialog contains the intended command before sending Enter with `cua_key {vk:13, lease}`.
5. `cua_wait_for {kind:"window", title:"Notepad"}`.
6. Type nothing between the Run dialog closing and the app appearing.

Known commands: `notepad`, `mspaint`, `taskmgr`, `ms-settings:`, `explorer.exe`.

**Typing text**

- `cua_type`: pure ASCII is sent as keystrokes; anything else goes through the child clipboard and is verified (`via:"clipboard"`, `verified:true`).
- `paste_unverified` means the focused control did not confirm the paste — inspect it before retrying.

**Virtual-key codes** (standard Windows)

| Key | vk | Key | vk |
|---|---|---|---|
| Backspace | 8 | Tab | 9 |
| Enter | 13 | Esc | 27 |
| Space | 32 | Digits 0–9 | 48–57 |
| Home | 36 | End | 35 |
| Arrows ←↑→↓ | 37–40 | Delete | 46 |
| R (Win+R) | 82 | Letters A–Z | 65–90 |
| F4 (Alt+F4) | 115 | F1–F12 | 112–123 |

## Troubleshooting

| Answer | Meaning | Do |
|---|---|---|
| `{"ok":false,"code":"pip_down",...}` | Host not running (normal after your harness exits). | `cua_up`, then `cua_status` for the fresh lease. |
| `code:"stale_input"` | Lease is old (cut/resume, pip restart). | `cua_status`; re-plan; never resend the old command. |
| `code:"disarmed"` | "AI input is cut." — kill switch pressed. | Wait for the person to re-arm, then `cua_status` for the new lease. |
| `code:"not_connected"`, `reason:"connecting"` | Link or sign-in still being established. | Wait; poll `cua_status`. |
| `code:"not_connected"`, `reason:"wait_auth_login"` | Windows sign-in needs a person. | Stop; ask the person to finish sign-in in the pip window. |
| `cua_screenshot` → `uia_error` "句柄无效。" right after connect | Known first-call flake. | Retry once. |
| `cua_window_shot` → `capture_failed` | Window cannot be captured (e.g. elevated). | Use `cua_screenshot`. |
| `code:"window_not_found"` | No window matched `title`/`hwnd`. | Re-run `cua_windows`; titles can be truncated. |
| Unscoped `cua_tree` → `window_not_found` right after a connect | No window is in the foreground yet (the session was just reattached). The helper is fine. | Pass an `hwnd` from `cua_windows`, or bring a window forward and re-check. Do not key or type while nothing is in front. |
| `code:"target_missed"` | The `hwnd`-scoped hit no longer belongs to that window (covered or moved). | Take a fresh shot; recompute the point; retry. |
| `code:"input_elevation_denied"` | Target is elevated above the helper. | `cua_screenshot` + plain `cua_click {x,y,lease}` (no hwnd). Keyboard input can be refused. |
| `code:"focus_changed"` | Foreground changed mid-action; nothing further was sent. Right after a close it is the normal receipt. | Re-check the foreground (`cua_tree` without `hwnd` or `title`); check `cua_windows` for what happened. |
| `code:"focus_unverified"` | Focus could not be confirmed; nothing was sent. | Re-establish the foreground; retry. |
| `code:"paste_unverified"` | Focused control did not confirm the paste. | Inspect the control before retrying. |
| `code:"input_refused"` | The child desktop did not accept the input. | Verify the target's state; retry deliberately. |
| `code:"input_partial"` | Only part of the keyboard batch or window click was accepted. | Verify what arrived (e.g. re-read the text) before continuing. |
| `code:"input_degraded"` | Injection failed cursor readback. | Retry a Human move to check recovery, or reconnect the child session. |
| `cua_wait_for` → `satisfied:false, timedOut:true, reason:"timeout"` | Nothing matched within `timeoutMs`. NOT proof of absence. | Confirm with `cua_element_at` at the point or a screenshot. |
| `code:"unknown_cmd"` / `code:"incompatible_host"` | Host/helper older than this command. | Do not automatically retry; the tools refuse rather than fall back. |
| `code:"invalid_mode_arguments"` | Input fields are missing, forbidden, or invalid for the selected mode. | Read the `missing`, `forbidden`, and `invalid` lists and rebuild the call for that mode. |
| `code:"invalid_arguments"` | Bad argument (e.g. a non-standard `controlType` in a `kind:"element"` wait). | Fix the arguments; pass values exactly as `cua_tree` shows them. |
| Fast `Alt+F4` answered ok, window still open | WinUI 3 silent no-op. | `mode:"human"` chord, or click the caption close button. |
| `wait_for kind:"text"` times out though `cua_tree` shows the text | Large tree; the search walks a different order under the 160-node budget. | Confirm with `cua_element_at` or a screenshot. |
| `cua_tree` shows only Panes; `wait_for` never finds the text | Elevated app, or a Chromium/Electron frame. | Read `references/surfaces.md`. |

## Read next

- **`references/tool-reference.md`** — tool arguments, documented types, ranges, defaults, reply fields, and return codes. Read it when you need a parameter you are unsure about, when a call was rejected with `invalid_arguments`, or before your first use of `cua_wait_for`, `cua_click`, or `cua_drag`.
- **`references/surfaces.md`** — per-app behaviour: elevated apps (Task Manager), Chromium/Electron, Windows 11 Notepad, title-bar menus, and shell/desktop traps. Read it before driving any of those, and whenever observation and reality seem to disagree.
