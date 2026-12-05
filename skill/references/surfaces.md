# Surfaces — per-app behaviour

Classes of Windows apps behave differently under the `cua_*` tools. Read this before driving any of the following, and whenever observation and reality seem to disagree.

## Elevated apps (e.g. Task Manager run as administrator)

| Attempt | Observed behavior |
|---|---|
| `cua_tree` | Can return a skeleton containing only Panes |
| `cua_wait_for` (text/element) | Can time out when the accessible tree lacks the target |
| `cua_window_shot` | Can return `capture_failed`. Use `cua_screenshot` to inspect the visible desktop. |
| `cua_click` with `hwnd` | Can return `input_elevation_denied` |
| `cua_key` while an elevated window is in front | Can return `input_elevation_denied` |
| `cua_screenshot` | Can capture the visible elevated window |
| `cua_click {x, y, lease}` without `hwnd` | Can reach elevated windows through the RDP mouse sink |

When targeted reads fail, bring the window forward and take a `cua_screenshot`. Confirm the intended control is visible at the exact hit point before using a click without `hwnd`. Refresh the capture if the window or its contents move.

## Chromium / Electron apps

- `cua_tree` can show a Pane-only frame. The tree walk recovers flat leaves tagged `recoveredDescendant:true`, but the `cua_wait_for` search does NOT use that recovery — do not trust waits inside these apps.
- Use `cua_element_at` at a point from a `cua_screenshot` instead.

## Windows 11 Notepad

- The window title is `无标题 - Notepad` — the app name stays English on a zh-CN system. Match on `Notepad`, not the localized prefix.
- Its unsaved-changes prompt (`保存` / `不保存` / `取消`) lives INSIDE the Notepad window's UIA tree — a Window "弹出窗口" subtree — NOT in a separate `#32770` dialog. `cua_windows` shows no new window. Waiting for a `#32770` (the classic Win32 idiom) will make you conclude "no dialog" and misjudge close behaviour. Drive the close-confirmation with `cua_wait_for {kind:"text", text:"不保存"}` and `cua_tree` scoped to the Notepad window itself.
- Notepad can autosave: some dirty closes show NO prompt at all and close silently. A missing prompt is not proof the document was saved.
- Fast `Alt+F4` is a silent no-op (WinUI 3): use `mode:"human"` on the same chord, or click the caption close button.
- Notepad 25H2 session restore can reopen a prior session's unsaved documents as new windows with matching geometry — look-alike windows are possible. Verify the actual document and the topmost `hwnd` through UIA or a screenshot before asserting content or acting.

## Title-bar system menus (all apps)

- Every window's title bar exposes a standing system MenuBar in the UIA tree: `TitleBar → MenuBar "系统菜单栏" → MenuItem "系统"`. It can satisfy a `kind:"element"` wait for `controlType:"MenuItem"` without any menu being open.
- Scope such waits to the popup window — by `hwnd` (or `title`) of the `#32768` system-menu popup — before treating a MenuItem hit as proof a menu opened.

## Search limits (any app)

- `cua_wait_for {kind:"text"}` CAN time out on text that `cua_tree` displays: on a large tree the search walks a different order under the 160-node budget and reports a plain `timeout` with no hint. A timeout is NOT proof of absence — confirm with `cua_element_at` at the point, or a screenshot, before concluding.
- `cua_element_at` can answer `found:true, name:null` on swatches and icons that carry no Name at that pixel (e.g. Paint's colour palette) — even though `cua_wait_for {kind:"text"}` finds the same swatch by name elsewhere in the tree.

## Shell and desktop

- The Windows Start menu is a shell overlay: `cua_wait_for {kind:"window"}` is not the way to confirm it — verify with `cua_screenshot`.
- With the desktop in front, `Alt+F4` can open the 关闭 Windows (Shut Down Windows) dialog in either mode. It may have sign-out selected and the confirm button focused. Verify the dialog is still in front, dismiss it with `cua_key {vk:27, lease}`, then verify it is gone.
- A leftover UWP `CoreWindow` (e.g. for 设置/Settings) can appear in `cua_windows` after its window is gone — confirm with a screenshot before acting on a surprising entry.
- Always-on-top Task Manager and PowerToys dialogs can cover caption buttons — check the desktop and the exact hit (`cua_element_at`) before clicking.
- Logon-trigger scheduled tasks can pop windows in a fresh child session; the startup marker itself leaves scheduled tasks alone.

## Infrastructure windows

- On an OLDER deployment, a Windows Terminal window titled with the path of `omo-pip-uia.exe` sits on the child desktop and shows in `cua_windows`. That window is infrastructure — never close it. (Newer deployments run the helper and the session marker windowless.)

## Right after connect

- The first `cua_screenshot` can fail once with `{"ok":false,"code":"uia_error","message":"句柄无效。"}` ("handle is invalid"). Retry once.
- `cua_tree` without `hwnd` or `title` can answer `window_not_found`: the session was just reattached and no window is in the foreground yet. That is not a helper failure — pass an `hwnd`, or click a window first. It also means a key or typing would have nowhere to land, so do not send any.
