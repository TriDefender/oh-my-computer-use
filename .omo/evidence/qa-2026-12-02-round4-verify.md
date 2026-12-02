# omo-pip QA round 4 — live verification of the round-3 fixes (2026-12-02)

**Deployment under test**
- Codex's round-3 commits landed in `E:\CUA` main as `98dbc5b` + `d6ecb6c` (tree hashes proven identical to its clone `7b0f4d0`/`7ef6915`; `git diff 7ef6915..HEAD` empty).
- Rebuilt all five binaries from committed source (`scripts/build.ps1`, `tools/list` smoke = 15 tools), deployed into `E:\CUA\omo-pip` (bridge backup `omo-pip-mcp3.exe.old-r3`).
- Host relaunched (`omo-pip-keep` pid 52872/43564, new build — status now carries `inputHealth`). **The live MCP bridges are still the old round-2 images** (started 22:23:53, before the deploy); the new bridge (with `cua_up` and the improved `pip_down` text) loads only after an opencode MCP-server reload. Helper auto-spawned new (pid 28472).
- Child session: same session 3 (`7a78855482a04fa781dc#0`), now ~55 min old, never logged off.

## Verdicts

| Issue | Verdict | Live evidence (round 4) |
|---|---|---|
| #12 Alt chords | **FIXED** | Alt+Space opened the real system menu (`#32768`, `element_at` proved `MenuItem "关闭(C)"`) in **fast and human** modes. Alt+F4 closed: Explorer (fast, human — the human receipt `focus_changed … released:[115,18]` still delivered the chord), and produced the dirty-Notepad save dialog then closed on 不保存. No stuck-Alt artifacts afterward (plain typing verified). Scan-`0x38` encoding works. |
| #16 click coordinate space | **FIXED** | `cua_click {x:1073,y:38,hwnd:788904}` — desktop-absolute over the target's own `关闭` button — **accepted** (reply echoes `x/y + desktopX/desktopY`), dialog appeared, window closed. The round-3 false `target_missed` is gone. Shot-relative form still selectable via `shotWidth/shotHeight` (per README). |
| #13 elevated targets | **FIXED (fail-loud)** | Elevated Task Manager (hwnd 1573920): helper `hwnd`-click → `input_elevation_denied` + usable hint; keyboard press into it → same refusal (no wasted send); plain-coordinate sink click closed it **first try** exactly as the hint says. |
| #8 CJK clipboard paste | **FIXED, with a caveat** | `cua_type "剪贴板"` → `via:"clipboard", verified:true`, document 53→56 chars (screenshot-adjacent via UIA char-count). Caveat: the **first** attempt earlier in the round returned `paste_unverified` while the PowerToys error dialog was alive (focus stealing) — success came after killing session-3 PowerToys. The re-arm tolerates clipboard churn but apparently not a mid-paste focus hijack. |
| #14 injection-decay detector | **LIVE as designed** | `cua_status.inputHealth`: `{state:"unknown"}` cold → `{state:"responsive", reason:"cursor_advanced", sampleAgeMs:129}` after three converged Human moves (`errorPx:1`). No false `input_degraded` on healthy input. Root cause of the original decay still unconfirmed — session 3 stayed healthy ≥55 min (decay observed 1/4 sessions to date). |
| #15 host lifecycle | **Reproduced, and the fix is now live-verified** | Two host deaths this round, each within seconds of *sibling* bridges exiting (bridge count 3 → 1): any bridge's harness-exit handler stops the **shared** host; the surviving old bridge then returned bare `pip_down: 操作已超时`. Manual `omo-pip-keep.exe` relaunch re-attached to disconnected session 3 without password both times (session never logged off — Notepad/Explorer/helper survived). **Post-fix verification (after the user reloaded opencode MCP):** the old bridges' teardown killed the host again (built-in repro), and the new bridge then (a) returned the descriptive `pip_down` — "The host is not running. Start omo-pip-keep.exe or call cua_up, then read cua_status for the current lease." — and (b) `cua_up` alone started the host and re-attached to session 3 with a fresh lease and `inputHealth: responsive`, no manual `keep.exe`. |

Also re-good in round 4: Human typing incl. CJK (`kp中文测试`), Human move convergence, caption-close end-to-end via tree-click, honest `focus_changed` chord receipts with `released` accounting, auto-sign-in on reconnect.

## New findings

### Issue #18 — Notepad 25H2 save prompt is an in-page WinUI dialog, not `#32770` — severity: high (agent trap)
The dirty-close dialog (`保存/不保存/取消`) is **inside the Notepad window's UIA tree** (`Window "弹出窗口"` subtree; buttons reachable via `cua_tree {hwnd: notepad}` and `cua_wait_for kind:"text" text:"不保存"`), and **`cua_windows` shows no new `#32770` window**. Any agent that waits for a `#32770` dialog (the classic Win32 idiom, and what round 3's own test code did) will conclude "no dialog" and misjudge close behavior. Worse: Notepad 25H2 **autosaves**, so some dirty-close sequences show NO prompt at all and close silently. Guidance: always drive the close-confirmation via `cua_wait_for kind:"text"` + `cua_tree` on the app window itself.

### Issue #19 — Titlebar exposes a standing system MenuBar that can fake `kind:"element" controlType:"MenuItem"` waits — severity: medium
`cua_tree` of a plain Notepad shows `TitleBar → MenuBar "系统菜单栏" → MenuItem "系统"`. The Codex probe spec ("wait for controlType MenuItem to prove Alt+Space") is satisfiable **without any popup** unless scoped to the `#32768` popup window/hwnd. Scope element waits by hwnd or class for menu proofs.

### Issue #20 — Sibling-bridge teardown kills the shared host (multi-bridge variant of #15) — severity: medium
Three bridges (multiple opencode harnesses) share one host. When any bridge's stdio EOFs (harness exit/GC), `StopHostOnHarnessExit` shuts down the host that other live bridges still serve. Reproduced twice in ~10 min with zero manual intervention. Guard idea: only stop the host when it has **no remaining connected bridges** (bridge count handshake), or make the teardown conditional on being the sole registered client.

### Minor
- `cua_wait_for {title}` can satisfy while the just-created window is still missing from `cua_windows` (class-filter lookup raced a cold Explorer launch ~1 s). Small enumeration-lag race; re-enumerate on lookup miss.

## Session state after round 4
Session 3 clean: all test Notepads closed with 不保存 (no session-restore look-alikes expected), Explorer closed, elevated TM closed, session-3 PowerToys killed (stops the error-dialog spam and its focus stealing; session-1 user PowerToys untouched). Session 3 remains connected+signed in, helper pid 28472 healthy, `inputHealth: responsive`.

## Pending for round 5
1. ~~Reload opencode MCP servers~~ **done** — new bridges loaded; `cua_up` recovery and descriptive `pip_down` verified (see #15 line above). Note the teardown-on-bridge-exit itself remains by design; recovery is what changed.
2. Original #14 decay: still needs a capture with the new diagnostics (`inputHealth` + win32Error) to confirm root cause; watch long sessions.
3. #20 guard fix (host survives non-terminal bridge teardowns) — still open as a design question now that `cua_up` makes recovery cheap.
