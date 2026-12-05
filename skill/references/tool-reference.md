# Tool reference — the 15 cua_* tools

Arguments, documented ranges, defaults, and behaviour from the tool schemas and implementation. Where a bound or default is omitted, check the schema for the deployed version. Field names are verbatim JSON.

## Reply envelope

- Success: `{"ok":true,"result":{...}}` (screenshot tools also return an `image/png` content block plus a metadata text block).
- Failure: `{"ok":false,"code":"<code>","message":"..."}`. A failure answer is data, not a crash — read `code` and act (see the return-code table at the bottom).

## Common to every input tool

`cua_click`, `cua_move`, `cua_type`, `cua_key`, `cua_scroll`, `cua_drag` all share:

- `lease` (string, REQUIRED) — from the most recent `cua_status` result. Missing, stale or unknown leases are rejected; call `cua_status` again and re-plan, never resend the old command.
- `mode` (string, enum `"fast"` | `"human"`, optional, default fast) — per action; mixing modes across actions is fine. Human requires a compatible child-session executor (`humanMode` in `cua_status` identifies support). Unsupported hosts refuse rather than falling back — do not automatically retry. All input uses the versioned envelope.
- Fast: direct programmatic injection, pixel-exact, built for bulk work. Human: relative motion from the current child pointer, interruptible paced keyboard input, and re-verification before every press.
- Fast and Human have different argument sets. The bridge can return `invalid_mode_arguments` with `missing`, `forbidden`, and `invalid` lists when the fields do not fit the selected mode.
- In Codex, the generated input-tool declarations may show only `mode`. In live `omo-pip` calls, the bridge received additional fields such as `x`, `y`, `dx`, `dy`, `delta`, and `lease`. Use the argument forms below.

## Lifecycle

### cua_up
No arguments. Start the pip window (the child desktop). No other omo-pip tool works until it is running. Idempotent: reports `running:true, started:false` when already up. Returns `{running, started, status}`. If `status.connected` is false, `status.reason` distinguishes `connecting` from `wait_auth_login` (startup failures surface as `host_missing` / `host_exited` / `host_start_timeout`).

### cua_down
No arguments. Stop the pip window. Idempotent: `stopped:false` when already down. The bridge stays connected to the MCP client, so `cua_up` brings it back.

### cua_status
No arguments. Reports connection, armed state, current input lease and host capabilities. Fields: `connected`, `armed`, `lease`, `humanMode` (executor support for Human mode), `cursor` (current guarded observation or null), `inputHealth`. When `connected` is false, `reason=connecting` means the connection or sign-in state is still being established; `reason=wait_auth_login` means a person must finish Windows sign-in in the pip window.

`inputHealth` reports the latest helper cursor evidence when available: two nearby, substantial Human move attempts with room to travel and no readback progress report `input_degraded`; a confirmed Human move clears it; a helper restart resets its observations. It describes the child injection lane only — it says nothing about the RDP mouse sink.

## Observe

### cua_windows
No arguments. Lists visible top-level windows inside the child session: `hwnd`, `title`, `class`, `process`, `x`/`y`/`w`/`h`. The schema says: prefer this before a full screenshot. Titles can be truncated; a leftover UWP `CoreWindow` can outlive its window.

### cua_screenshot
No arguments. Captures the child session desktop at native desktop pixels (`desktopWidth` x `desktopHeight`), not the scaled pip view. Returns `image/png` plus metadata: `width`, `height`, `desktopWidth`, `desktopHeight`. This is z-order truth — what is actually on top. Schema guidance: use only when `cua_tree` and `cua_window_shot` cannot see the target.

### cua_window_shot
Arguments: `hwnd` (integer) or `title` (string). Captures one program window at native window pixels (`windowW` x `windowH`, no scaling), from the window itself — works even when covered. Returns `image/png` plus metadata: `width`, `height`, `hwnd`, `windowX`, `windowY`, `windowW`, `windowH`. Coordinates in the image are relative to the captured visible frame; use the returned `width`/`height` as `shotWidth`/`shotHeight` when clicking. `capture_failed` → use `cua_screenshot`.

### cua_tree
Arguments: `hwnd` (integer), `title` (string), `depth` (integer, default 3, max 6). Reads the UI Automation tree for a window — the DOM-like path. Capped at 160 nodes; `truncated:true` when cut. Nodes with unavailable bounds omit `x`, `y`, `w`, `h`. Returns `window_not_found` for an unmatched title. Omit both `hwnd` and `title` to read the foreground window — that is your foreground check before keying or typing.

### cua_element_at
Arguments: `x`, `y` (integers, REQUIRED; native desktop pixels, same space as `cua_screenshot`, virtual-screen origin). Reports the UIA control at one point: `found`, `controlType`, `name`, `automationId`, `class`, bounding rect, `enabled`/`offscreen`/`focused`, plus the top-level window (`hwnd`, `title`) under the point — `found:false` still names that window. No image is returned. Use it when you must know what is at a specific pixel before `cua_click`.

### cua_wait_for
One call instead of polling. Blocks the omo-pip channel until it returns (calls are serialized).

| Argument | Type | Rules |
|---|---|---|
| `kind` | string, REQUIRED | `"window"` \| `"text"` \| `"element"` \| `"stable"` |
| `title` | string | The target title for `kind:"window"`; also scopes `text`/`element`/`stable` to one window |
| `text` | string | For `kind:"text"`: UIA Name substring (containment, not equality — pass the exact text `cua_tree` shows; matching ignores letter case) |
| `automationId`, `name`, `controlType` | string | For `kind:"element"`: at least one required. `controlType` must be a standard UIA type exactly as `cua_tree` shows (e.g. `ControlType.Window`); anything else ends the wait immediately with `invalid_arguments` |
| `hwnd` | integer 1..9223372036854775807 | Scopes the search to one window. In JavaScript clients, use only exact safe-integer handles (up to `9007199254740991`). Use `title` if a handle cannot be represented exactly. |
| `timeoutMs` | integer 0..15000, default 5000 | `0` = check once; `kind:"stable"` needs a value above 0 |
| `pollMs` | integer 100..5000, default 250 | `kind:"stable"` defaults to 500 and needs at least 400 |
| `absent` | boolean | Inverts `window`/`text`/`element`: satisfied when the target is gone; a scope window that disappears satisfies immediately |

Behaviours:

- `kind:"window"` matches top-level window title substrings. The Windows Start menu is a shell overlay — verify it with `cua_screenshot`.
- `kind:"text"` / `kind:"element"`: pass `hwnd`/`title` to scope. An unscoped search walks the desktop tree bounded at 160 nodes like `cua_tree` and can miss an element beyond that bound.
- `kind:"stable"`: satisfied by two consecutive identical captures. Scope it with `hwnd`/`title` when a blinking caret never settles.
- Returns `satisfied:true/false` with `elapsedMs` and `polls`. A timeout is a normal answer: `ok:true, satisfied:false, timedOut:true, reason:"timeout"` — not an error, and not proof of absence.
- When satisfied, inspect the result with `cua_tree` or `cua_window_shot`.
- Against an older host/helper without these commands, the wait ends immediately with an `unknown_cmd` error.

## Input

### cua_click
`lease` (required), `mode`, `x`, `y` (integers), `button` (`"left"` | `"right"` | `"middle"`), `hwnd` (integer), `shotWidth`, `shotHeight` (integer pixel dimensions).

- Fast (default): requires `x`,`y` — native child-desktop pixels, with or without `hwnd`. Does not move the physical cursor.
- With `hwnd`: verifies the hit belongs to that window; a covered or moved target answers `target_missed`.
- Without `hwnd`: the click goes through the RDP mouse sink and can reach elevated windows. Verify the hit point on a fresh desktop capture before clicking.
- Image-relative form: `x`,`y` are relative to a `cua_window_shot` image only when the call also passes `hwnd` and at least one positive `shotWidth`/`shotHeight` from that shot; the other dimension defaults to the window's current visible frame.
- Human: takes no coordinates at all (schema forbids `x`,`y`,`hwnd`,`shotWidth`,`shotHeight`) — it clicks at the current child pointer position. Move there first with `cua_move`.

### cua_move
`lease` (required), `mode`, `x`, `y` (integer desktop coordinates), `dx`, `dy` (signed integer pixel offsets).

- Fast: requires absolute `x`,`y` (native desktop pixels from `cua_screenshot`); `dx`/`dy` forbidden.
- Human: requires relative `dx`,`dy`; `x`/`y` forbidden. Human moves produce cursor readback evidence that feeds `inputHealth`.

### cua_type
`lease` (required), `mode`, `text` (string, REQUIRED, Unicode). Does not use the physical keyboard.

- Pure ASCII goes out as key events.
- Anything else travels via the child session's clipboard (set by the helper, then pasted); the reply carries `via:"clipboard"`, `verified:true`.
- `paste_unverified`: the focused control did not confirm the paste — inspect it before retrying.
- Fast typing performs no focus verification — check the foreground first (`cua_tree` without `hwnd` or `title`).

### cua_key
`lease` (required), `mode`, `vk` (integer 1..254, REQUIRED), `ctrl`, `alt`, `shift`, `win` (booleans).

- No target parameter: the key always goes to the foreground window. In Fast mode there is no focus verification — confirm the foreground with `cua_tree` without `hwnd` or `title` before any chord. Never send Enter blind.
- Human chords re-verify focus before every press and return a receipt with `released`/`unreleased` lists. `focus_changed` right after a close is the normal honest answer; `focus_unverified` means nothing was sent.
- `ok:true` proves only that the keys were injected — verify the effect in `cua_windows`.
- Fast `Alt+F4` (`vk:115, alt:true`) is a silent no-op on WinUI 3 apps (Windows 11 Notepad, Paint) — use `mode:"human"` or click the caption close button.
- With the desktop in front, `Alt+F4` can open the 关闭 Windows dialog in either mode; verify the dialog is still in front, dismiss it with `cua_key {vk:27, lease}`, then verify it is gone.

### cua_scroll
`lease` (required), `mode`, `x`, `y` (optional integers; where to scroll), `delta` (integer -32768..32767; wheel amount, typically 120 or -120; REQUIRED for Fast). Human requires `mode:"human"` and the shared `lease`. Live validation reached the lease check both with and without `delta`.

### cua_drag
`lease` (required), `mode`, `startX`, `startY`, `endX`, `endY` (integer desktop coordinates), `dx`, `dy` (signed integer pixel offsets), `durationMs` (integer 100..3000, default 400), `button` (`"left"`).

- Fast: requires `startX,startY,endX,endY` — both points are native desktop pixels, not window-local pixels. For a point measured on a window shot, add that shot's `windowX`/`windowY` to both points.
- Human: requires relative `dx`,`dy`.
- Cutting AI control stops the drag at the current point. A Human drag that ends off-target answers `target_missed` with the distance; the button was released there.

## Return codes

Meaning and action, with exact host messages where the source has one.

| Code | Meaning | Do |
|---|---|---|
| `pip_down` | The host is not running ("Start omo-pip-keep.exe or call cua_up, then read cua_status for the current lease."). | `cua_up`, then `cua_status` for the fresh lease. |
| `not_connected` | "Child transport is not ready." Distinguish via `cua_status.reason`: `connecting` (wait and poll) or `wait_auth_login` (a person must finish Windows sign-in). | Per reason. |
| `stale_input` | "Discard this request. New actions require the current status lease." | `cua_status`; re-plan; never resend the old command. |
| `disarmed` | "AI input is cut." — the kill switch was pressed. | Wait for the person to re-arm; then `cua_status`. |
| `capture_failed` | The window could not be captured by `cua_window_shot` (e.g. elevated). | Use `cua_screenshot`. |
| `window_not_found` | "Window was not found." | Re-run `cua_windows`; titles can be truncated. |
| `target_missed` | "The target window is covered or has moved. Take a new window screenshot." (Also Human drag off-target.) | Take a fresh shot; recompute; retry. |
| `input_elevation_denied` | "The target is elevated above the child helper. For a click, use plain desktop x,y without hwnd." | Verify the hit point on a fresh desktop capture before using `cua_click {x,y,lease}` without `hwnd`. Keyboard input can be refused. |
| `focus_changed` | "The child foreground window or focused control changed; nothing further was sent." Normal right after a close. | Re-check foreground (`cua_tree` without `hwnd` or `title`); check `cua_windows`. |
| `focus_unverified` | "The child foreground window could not be verified; nothing further was sent." | Re-establish the foreground; retry. |
| `paste_unverified` | "The focused control did not confirm the paste. Inspect it before retrying." | Inspect before retrying. |
| `input_refused` | "The child desktop did not accept the input." | Verify target state; retry deliberately. |
| `input_partial` | "The child desktop accepted only part of the keyboard batch." (Window-click variant: "…did not accept the complete window click.") | Verify what arrived before continuing. |
| `input_degraded` | "Child injection failed cursor readback. Retry a Human move to check recovery, or reconnect the child session." | Retry a Human move; or reconnect. |
| `invalid_mode_arguments` | Fields do not fit the selected input mode. | Use `missing`, `forbidden`, and `invalid` to correct the call. |
| `invalid_arguments` | Schema validation failure; also an unknown `controlType` in a `kind:"element"` wait. | Fix the arguments; pass values exactly as `cua_tree` shows. |
| `unknown_cmd` | The host/helper is older than this command. | Do not automatically retry. |
| `incompatible_host` | A version-mismatched host refuses rather than guessing or falling back. | Do not automatically retry. |
| `timeout` (wait reason) | `cua_wait_for` matched nothing within `timeoutMs`: `ok:true, satisfied:false, timedOut:true`. | Not proof of absence — confirm with `cua_element_at` or a screenshot. |

Rarer sourced codes, all meaning "nothing further was sent": `session_changed` / `console_changed` / `helper_changed` (the child session, console or helper changed), `context_unverified`, `cursor_unavailable`, `cursor_moved` ("The child cursor moved before the press; nothing was pressed."), `run_timeout` ("The action exceeded its time budget"), `input_stuck` (earlier input could not be released; nothing new is sent until it is), `input_busy` (another input action is running; nothing was queued or replayed).

## Virtual-key codes (standard Windows)

| Key | vk | Key | vk |
|---|---|---|---|
| Backspace | 8 | Tab | 9 |
| Enter | 13 | Esc | 27 |
| Space | 32 | Digits 0–9 | 48–57 |
| Home | 36 | End | 35 |
| Arrows ←↑→↓ | 37–40 | Delete | 46 |
| R (Win+R) | 82 | Letters A–Z | 65–90 |
| F4 (Alt+F4) | 115 | F1–F12 | 112–123 |
