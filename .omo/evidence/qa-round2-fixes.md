# omo-pip round 2 fixes and verification

Base checkout `6733a98`, including the round-one fixes in `c36a516`. Production changes are in local commit `fca7154`. Release outputs and test receipts are under `dist`. The original QA report was read in place.

## #7 — Keyboard delivery after Human pointer activity

**Root cause and scope.** The current Fast key, Fast Unicode, Human key, and Human Unicode routes all called `IMsRdpInputSink.SendKeyboardEvent`. A successful sink HRESULT was treated as delivery. `PostMessage` and `ChildWindowFromPoint` were unused declarations in this checkout. Fast pointer sends update host marker coordinates and Human relative moves update that marker from child cursor readback. Neither value was passed to keyboard sends. The evidence establishes the shared keyboard dependency and lack of a delivery check. The cause of the sink dropping events in the original soak remains unconfirmed.

**Fix.** The selected child-session helper now issues keyboard input through Win32 `SendInput`. Fast chords are submitted together and Fast Unicode retains the paced code-unit route. Human input retains its lease, session, focus, pacing, and owed-release checks. The helper rechecks the native focus identity on Human presses. Fast success requires the helper to acknowledge the full event batch. The host returns `input_sink_dead` on an ambiguous or missing acknowledgement and preserves explicit refusal from the child. The helper tries to release any presses in a partially accepted Fast batch, without replaying it. Status reports the keyboard backend separately from the existing `input` field.

**Evidence.** Host boundary tests covered full and empty acknowledgements and verified that keyboard requests contain no pointer coordinates. The Win32 helper boundary refused keyboard input without a valid child session. Host mode dispatch, Human adapter, Human guard, and Human keyboard suites passed. Win32 acceptance confirms queuing. The original mid-session failure and Notepad input after a live Human drag were not reproduced in the test desktop.

## #8 — Unicode clipboard paste verification

**Root cause and scope.** Ctrl+V used the same keyboard sink as #7 and the reply inferred success from its submission. The clipboard writer also opened with a null owner before `EmptyClipboard`, which can leave no owner for `SetClipboardData`. The relative contributions of those paths to the reported live failure are unconfirmed.

**Fix.** The helper provides a temporary native clipboard owner, checks the clipboard write, and records a token, clipboard sequence, foreground, and focused UIA value. The new keyboard route verifies the token, sequence, and focus before the one Ctrl+V batch. A bounded readback through UIA Value or Text patterns checks for a change containing the inserted text in the same control. A successful reply includes `verified:true`. An unverifiable result returns `paste_unverified` with an inspection hint. Automatic Ctrl+V replay is disabled. A control without readable value or text, including password fields, can leave a delivered paste unverifiable.

**Evidence.** The host fixture required readback for success and checked a single Ctrl+V chord on failure. The helper fixture tested Unicode insertion, unchanged values, unrelated edits, and Windows newline normalization. No live clipboard write or paste was performed in Notepad or GitHub Desktop.

## #9 — Pane-only Chromium UIA trees

**Root cause and scope.** The tree used repeated UIA child queries exclusively. The report found a provider boundary where the normal walk surfaced window shells while descendant queries could see controls.

**Fix.** A Pane-only branch or shell can recover non-Pane descendants through a descendant query. Recovered controls are flat leaves because their parent chain is unknown. Recovery shares the existing 160-node reply budget and has a bounded number of fallback queries. Provider errors retain the existing partial-tree handling. The MCP tool description points to element-at and wait as ways to inspect a sparse Chromium tree.

**Evidence.** The UIA suite supplied a Pane-only shell and used a real Win32 fixture provider. Recovery added its named Button, preserved the budget, and identified the resulting tree as informative. GitHub Desktop's live UIA provider and the reported eight-node tree were not reproduced.

## #10 — Caption clicks

**Root cause and scope.** `GetWindowRect` includes invisible resize borders. A frame-relative caption coordinate can therefore be offset when mapped through the full window rect. The original path also injected via the scaled RDP surface. The exact cause of each reported miss is unconfirmed.

**Fix.** Window capture crops `PrintWindow` output to the valid intersection with DWM extended frame bounds, with the full window rect as fallback. Window listings, shot metadata, hash geometry, and window-relative clicks use the same bounds. A Fast click with `hwnd` now places the child cursor at the native pixel and sends a guarded button pair on the child desktop. Windows or the app receives the native hit test. The helper reports a miss if the point belongs to another window. This applies to Fast clicks using `hwnd` and the current window shot.

**Evidence.** The helper fixture checked actual window-shot metadata against the click rectangle, the eight-pixel frame-crop case, and fallback for invalid DWM bounds. The host fixture asserted the mapped native caption coordinates and propagated a covered-window refusal without retry. The test desktop did not expose a readable desktop screen DC, so the desktop-pixel hash portion was skipped. Window capture and resize hashing passed. Actual close, minimize, and restore clicks on the reported apps were not exercised.

## #11 — Human drag with an unresolved focus HWND

**Root cause.** The focus guard requires a native focused HWND distinct from the foreground HWND. Controls such as RichEditD2D can expose accessibility focus without a corresponding child HWND.

**Fix.** The refusal remains `focus_unverified`. When the native focus query succeeds and cannot resolve a separate HWND, the reply adds `reason:"focus_hwnd_unresolvable_class"`, the class when available, and a Fast drag or Shift+arrow hint. An unavailable foreground or failed focus query retains the generic refusal.

**Evidence.** The host fixture covered an unresolved RichEditD2D reading and an unavailable foreground. The Human guard suite passed. The original Notepad focus reading was simulated, and an interactive RichEditD2D drag was not exercised.

## Build and boundary receipt

```text
scripts/build.ps1 exit 0 (compiler warnings treated as errors)
omo-pip-mcp3.exe, omo-pip-keep.exe, omo-pip-uia.exe,
omo-pip-enable.exe, omo-pip-marker.exe
tools/list smoke passed (15 tools)

omo-pip/qa/a-boundary.ps1 exit 0
25/25 steps passed
mode-contract-test       989 passed, 0 failed
host-boundary-test       272 passed, 0 failed
host-mode-dispatch-test  818 passed, 0 failed
host-route-test          374 passed, 0 failed
mcp-boundary-test        528 passed, 0 failed
mcp-image-test            64 passed, 0 failed
wait-for-test             38 passed, 0 failed
uia-commands-test         37 passed, 0 failed
drag-plan-test            38 passed, 0 failed
input-gate-test           28 passed, 0 failed
natural-input-test        39 passed, 0 failed
schema-evaluate.py       744 passed, 0 failed

Additional standalone host suites
human-adapter-test       133 passed, 0 failed
human-guard-test          62 passed, 0 failed
human-keyboard-test      105 passed, 0 failed
```

Full logs are in `dist/qa-round2-build/build.log` and `dist/qa-round2-receipts/a-boundary-green.full.log`. The boundary fixtures now assert the round-one `connecting`, `wait_auth_login`, and `reason:"timeout"` replies. Schema, stale lease, window-not-found, and capture error regressions remain covered by the boundary suites.

The original checkout rejected writes to `.git/index.lock`. The source changes are present in the original worktree and the local commits are in `dist/qa-round2-commits`, with a bundle at `dist/qa-round2-fixes.bundle`. Commits in the clone are unsigned because the configured GPG key was inaccessible to the sandbox. No network or push was used.
