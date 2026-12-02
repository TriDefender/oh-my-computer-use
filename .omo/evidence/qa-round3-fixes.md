# omo-pip round 3 fixes and verification

Base `42084cd`, including round-two production commit `5cde8e4`. Changes were built and tested without network access. The Round 3 live report was read in place. The binaries were kept in the QA build directory, so the new behavior still needs verification in an interactive RDP child.

## #12 — Alt chords

- **Cause.** The helper submitted generic `VK_MENU` as a virtual-key event. The live report isolated the failure to Alt in both modes from the first press. The old RDP sink sent a scan code.
- **Fix.** Generic Alt and explicit left Alt encode scan `0x38` with `KEYEVENTF_SCANCODE` and `wVk=0`. Right Alt sets the extended flag for E0 38. Releases use the same encoding plus `KEYEVENTF_KEYUP`. Both modes share this helper encoder. Other keys keep the existing encoding.
- **Evidence.** Native field tests cover generic Alt, left Alt, right Alt, Space, and F4 on press and release. The host boundary asserts Alt remains held across the Space press/release in the shared chord. Host mode dispatch and Human keyboard suites passed. Actual delivery of Alt+Space, Alt+F4, and Alt+Tab is pending live verification.

### Live Alt+Space probe

1. Open a disposable Notepad document inside the child session. Use `cua_element_at` on its editor to identify the current HWND, then use a plain Fast click to focus the editor. Record the current lease and the top-left caption position from the screenshot or DWM frame. Use the actual editor and HWND, since restored windows can look identical.
2. Establish that the caption has no open system menu. From that focused editor, call `cua_key {"vk":32,"alt":true,"mode":"fast","lease":"<current>"}`. Poll the top-left caption area with `cua_element_at`, or use unscoped `cua_wait_for` with `kind:"element"`, `controlType:"MenuItem"`, and the localized system-menu Close or Move label. Inspect the returned bounds against a desktop screenshot of the menu over the selected Notepad. A key reply alone is insufficient. Fail if the system-menu element does not appear within two seconds or belongs to another window.
3. Send Escape, confirm the menu disappears, and refocus the same editor. Repeat with `mode:"human"`. Record the key reply and release facts as well as the menu element. If opening the native menu changes focus during the Human chord, guarded cleanup may report the focus change while releasing the held keys. The menu still must appear and no Alt release may remain owed. Send a plain printable key after dismissing the menu to check it is no longer acting as an Alt chord.

## #16 — Click coordinate space

- **Cause.** Merely including `hwnd` added the DWM origin to the desktop point, which could send the hit test away from the proven target.
- **Fix.** `x,y` now default to desktop pixels with or without `hwnd`. A positive `shotWidth` or `shotHeight` explicitly selects the existing image-space mapping with `hwnd`. The other dimension defaults to the visible frame. The tool description and README identify both forms. HWND hit testing still refuses clicks through an overlapping window.
- **Evidence.** The host fixture uses a nonzero frame origin and confirms that absolute `(976,45)` and image-relative `(936,15)` both send `(976,45)` to the helper. The absolute form makes no rect lookup. It also checks that an occlusion refusal propagates without a retry. The live Notepad Close button was not clicked with the new absolute form.

## #13 — Higher-integrity input targets

- **Cause.** UIPI prevents the child helper from injecting into a higher-integrity window. A putative send acknowledgement did not prove target delivery. The RDP mouse sink has a different path.
- **Fix.** Compare token integrity RIDs for the helper and the hit-tested HWND (window clicks) or focused HWND (keyboard presses). A known higher target produces `input_elevation_denied` and guidance to use plain desktop-coordinate clicks via the sink. The keyboard check excludes release-only calls so it cannot prevent guarded cleanup of held keys. A token that cannot be queried does not establish elevation. Secure desktop behavior remains a blind spot.
- **Evidence.** The UIA fixture reads a real Windows token RID, tests higher/equal/unreadable integrity comparisons and checks the refusal hint. The host fixture proves the refusal survives both HWND clicks and Fast keys. Elevated Task Manager and secure UAC were not exercised with these binaries.

## #15 — Host recovery after bridge exit

- **Cause.** Production bridge EOF deliberately runs `StopHostOnHarnessExit`. The bridge asks the colocated host to shut down while leaving the child signed in. This explains shutdown after an orderly client reload. The unrelated first-start exit at roughly 15 seconds remains unconfirmed.
- **Fix.** `pip_down` distinguishes a missing local host process from an unavailable pipe when the process inventory succeeds. Both replies name the manual executable and `cua_up`, then direct the caller to refresh status and the lease. The existing lifecycle and explicit launch remain in place.
- **Evidence.** Real stdio bridge processes and isolated GUID pipes exercised clean EOF, the down response, a host returning after the replacement bridge had already started, and a replacement bridge attaching to a host that was already listening. The fixtures do not start the deployed host or exercise Windows logon and reattachment.

## #14 — Injection decay detection

- **Cause.** The live symptoms persisted across a helper restart, while sink clicks still moved the real cursor. The underlying session state and elevated/UAC timing correlation are unconfirmed.
- **Fix.** The helper records cursor readback from requested Human relative moves. A substantial step with room inside the clip and virtual screen, followed by no motion, counts as evidence. Two eligible stalls within 30 seconds report `inputHealth.state:"input_degraded"`. The observation includes the reason, stall count, sample age, and Win32 error when a send is rejected. A confirmed move clears the latch. Diagnostics surface in status and movement receipts. Human move remains available to test recovery, and keyboard presses report `input_degraded` while the latch is set. Status is read-only, and a helper restart begins a new observation history. Movement still reports actual residuals and `no_progress`/ `target_missed` as before.
- **Evidence.** Boundary tests cover clipping and small steps, first-stall suspicion, the second-stall transition, gap expiry, readback recovery, and status parsing when the cursor is hidden. No production mouse input or artificial cursor nudge was used by these tests. Live decay and its correlation with elevation were not reproduced.

## #17 — Operational traps

- **Cause.** Logon tasks can start apps inside the child. Always-on-top windows can cover intended hits. Notepad can restore unsaved documents into new windows after logoff, and window titles have a bounded length.
- **Fix and verification.** README troubleshooting now covers Task Manager and PowerToys occlusion, Notepad restore, title truncation, foreground/HWND verification, and the Chromium UIA fallback. The startup marker retains its existing behavior, including leaving scheduled tasks alone. The report provides live evidence for these traps. No startup tasks or user windows were changed to retest them.

## #8 follow-up — RDP child CJK paste

- **Cause.** An unconditional sequence-number equality check could fail even when the clipboard still held the requested Unicode, or when it could be restored. The exact contribution of `rdpclip.exe` has not been traced.
- **Fix.** On sequence mismatch, compare actual `CF_UNICODETEXT` with the requested text. Identical data can proceed. Changed or unreadable data gets one bounded re-arm and a second check, retaining the original focus and post-paste baseline. Check focus and child session again before dispatch. Ctrl+V is submitted once. UIA Value/Text readback still determines verified success.
- **Evidence.** Helper tests cover identical data, one re-arm, repeated mismatch, and a focus change during re-arm. Existing host tests still require a single Ctrl+V and post-paste confirmation. A live CJK insertion in the RDP child remains unconfirmed. The live check is to paste distinctive CJK text into a disposable Notepad editor and require both `via:"clipboard", verified:true` and the exact text in the document once.

## Build and regressions

```text
scripts/build.ps1 exit 0, release workflow compiler flags, /warnaserror+
omo-pip-mcp3.exe, omo-pip-keep.exe, omo-pip-uia.exe,
omo-pip-enable.exe, omo-pip-marker.exe
tools/list smoke passed (15 tools)

omo-pip/qa/a-boundary.ps1 exit 0, 25/25 steps passed
mode-contract-test        989 passed, 0 failed
host-boundary-test        279 passed, 0 failed
host-mode-dispatch-test   818 passed, 0 failed
host-route-test           374 passed, 0 failed
mcp-boundary-test         534 passed, 0 failed
uia-commands-test          62 passed, 0 failed
wait-for-test              38 passed, 0 failed
mcp-image-test             64 passed, 0 failed
drag-plan-test             38 passed, 0 failed
input-gate-test            28 passed, 0 failed
natural-input-test         39 passed, 0 failed
schema-evaluate.py        744 passed, 0 failed

Additional offline suites
human-adapter-test        133 passed, 0 failed
human-guard-test           62 passed, 0 failed
human-keyboard-test       105 passed, 0 failed
paced-typing-test         239 passed, 0 failed (cached pinned Unicode fixture)
```

Logs are in `dist/qa-round3-build/build.log`, `dist/qa-round3-receipts/a-boundary-green.full.log`, and `dist/qa-round3-extra`. The desktop-pixel hash preflight still skipped that portion because the test desktop had no readable screen DC. Window capture and resize hash coverage ran, along with the existing round-one and round-two boundary assertions. No deployment or push was performed.

Direct staging failed with permission denied on `.git/index.lock`. Production commit `7b0f4d0` and the QA/evidence commit live in `dist/qa-round3-commits`. The local bundle is `dist/qa-round3-fixes.bundle`, based on `42084cd`.
