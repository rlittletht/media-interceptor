# Status

Current phase: 4 automatic keyboard hook lifecycle management + full-screen RDP eligibility policy + experimental Windows-key shortcut capture — implemented; awaiting manual validation.

## Phase 1 implementation
- Added `LocalMediaController.slnx`.
- Added WPF executable targeting `net10.0-windows10.0.19041.0`.
- Added platform-independent Core project and xUnit test project.
- Implemented keyboard and consumer HID Raw Input registration with `RIDEV_INPUTSINK` and `RIDEV_DEVNOTIFY`.
- Implemented `WM_INPUT`, `WM_INPUT_DEVICE_CHANGE`, bounded two-pass RAW data reads, keyboard parsing and HID report enumeration.
- Implemented media usage and media VK candidate mapping.
- Implemented bounded/batched diagnostics, clear/copy/filter controls and raw HID hex fallback.
- Implemented registration and shutdown cleanup; ordinary keyboard logging is opt-in.
- No media actions, suppression or startup behavior is implemented.

## Automated validation
- `dotnet restore LocalMediaController.slnx` — passed.
- `dotnet build LocalMediaController.slnx -c Debug --no-restore` — passed, 0 warnings, 0 errors.
- `dotnet test tests\LocalMediaController.Tests\LocalMediaController.Tests.csproj -c Debug --no-build` — passed, 18 tests, 0 failures.

## Manual validation required
Phase 2 has not been run. Do not infer RDP success from receipt or from this build.

1. Launch locally with `dotnet run --project src\LocalMediaController\LocalMediaController.csproj -c Debug --no-build`.
2. Leave ordinary keyboard diagnostics off. Confirm the status reports successful registration and both device classes.
3. Press available local media keys while the diagnostic window is focused.
4. Repeat with another local application focused.
5. Repeat with the RDP client in windowed mode.
6. Repeat with RDP full-screen and Windows combinations sent to the remote session.
7. Repeat for every available media device.
8. Test press/release, repeats, reconnect and unplug/replug.
9. Record only sanitized results: Windows version, RDP client/version, device class/path hash or name category, delivery mode, VK or HID usage, press/release/repeat, duplicates, and whether local or remote effects already occur.

## Open questions
- Does the local RDP client allow background Raw Input delivery for the user's media keys?
- Are media events keyboard VKs, consumer HID reports, both, or neither?
- Do local or remote applications already react to the same events?

## Validation record
Record Windows version, RDP client/version, device, focus mode, observed events, local effect, remote effect and duplicate/repeat behavior. Do not include typed text or sensitive device details in shared logs.

## Next action
Perform manual Phase 3 validation locally with suppression + action dispatch enabled and verify local media/volume outcomes.

## 2026-12-07 Phase 2 validation results (confirmed)
- With Microsoft Windows App (`msrdc.exe`) maximized/focused and delayed hook reinstall applied:
  - Raw Input continues receiving physical consumer HID press/release reports.
  - `WH_KEYBOARD_LL` receives corresponding injected media virtual key events.
  - Media key-down/key-up suppression works for tested media keys.
  - Windows App remote volume indicator was no longer shown during physical volume knob operation.
  - Ordinary keyboard events were passed through.
  - Raw Input delivery remained unaffected by suppression.
- Remaining verification item: absence of remote volume indicator was observed; actual remote-side volume level should still be independently confirmed.

## 2026-12-07 Phase 3 implementation update
- Implemented local media action dispatch architecture:
  - Raw Input is the only hardware input source for dispatch.
  - KeyboardHook remains suppression/diagnostic only.
  - DirectHid remains diagnostic only.
- Added testable Core contracts and policy:
  - `ILocalVolumeService`, `ILocalMediaPlaybackService`, `ILocalMediaActionDispatcher`.
  - Dispatch policy gating (`Enable Local Media Actions`, suppression required, RDP foreground required).
  - Release-report blocking and duplicate prevention for non-volume actions.
  - Volume clamping helpers and configurable step support.
- Added Windows adapters:
  - NAudio Core Audio volume service (`VolumeUp`, `VolumeDown`, `ToggleMute`, state query).
  - GSMTC media playback service (`Next`, `Previous`, `PlayPause`, `Stop`) with capability checks.
- Added async dispatch worker so actions execute outside hook callback and Raw Input window message handling.
- Added UI features:
  - `Enable Local Media Actions` checkbox (default off).
  - Manual test buttons for volume/media commands.
  - Configurable volume step (`2%` default) and local volume/mute state display.
- Generic HID decoding remains partially unresolved for the tested device path; scoped fallback for `VID_3434/PID_0161` (`0x04 + little-endian usage16`) remains active.

### Automated validation (Phase 3 update)
- `dotnet build LocalMediaController.slnx -c Debug` — passed.
- `dotnet test tests\LocalMediaController.Tests\LocalMediaController.Tests.csproj -c Debug` — passed, 45 tests, 0 failures.

## 2026-12-07 Phase 3 integration-path investigation update
- Investigated end-to-end execution path from `WM_INPUT` receipt through local action execution for the msrdc-focused scenario where suppression worked but local actions did not execute.
- Identified concrete implementation defect: `BuildDispatchContext` was executed on the background dispatch worker thread but directly read WPF controls (`EnableLocalMediaActionsCheckBox`, `SuppressMediaKeysCheckBox`), creating an invalid cross-thread UI access point.
- Applied minimal fix:
  - Added thread-safe UI configuration snapshots for dispatch gating (`local actions enabled`, `suppression enabled`) updated on UI thread.
  - Dispatch worker now consumes snapshots without touching WPF controls.
- Added explicit dispatch-stage diagnostics (unfiltered for visibility, independent of action execution):
  - candidate mapped,
  - queue accepted/rejected,
  - dequeued,
  - policy inputs,
  - policy evaluation reason,
  - execution started,
  - execution completed (success/failure and reason).
- Confirmed rejected actions are now logged explicitly.
- Diagnostic display filters no longer hide dispatch-stage traces because dispatch-stage logs bypass filter checks.

### Automated validation (integration-path fix)
- `dotnet build LocalMediaController.slnx` — passed.
- `dotnet test tests\LocalMediaController.Tests\LocalMediaController.Tests.csproj -c Debug` — passed, 46 tests, 0 failures.

### Manual validation required (next)
- Re-run with msrdc focused and suppression enabled to confirm Raw Input hardware actions now both suppress remote indicator and execute local actions.
- Capture dispatch-stage diagnostics for at least one successful and one rejected action path.

## 2026-12-07 Phase 2 experimental diagnostics update
- Updated manual finding: Raw Input background capture works with Microsoft Windows App Remote Desktop maximized and focused.
- Previous apparent failure was caused by media-only filtering hiding undecoded HID reports.

## 2026-12-08 Phase 4 implementation update
- Implemented automatic keyboard hook lifecycle management in the WPF host:
  - Added foreground monitoring with `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)`.
  - Added automatic delayed hook reinstall scheduling when foreground moves to RDP (`msrdc`/`mstsc`).
  - Added cancellation and coalescing behavior for duplicate/changed foreground transitions.
  - Added foreground re-check guard at timer execution to skip reinstall when context changed.
  - Preserved existing manual reinstall path and existing suppression/local-action behavior.
- Added testable lifecycle decision logic in Core:
  - `HookLifecyclePolicyState`, `HookLifecycleDecision`, and `ForegroundSnapshot`.
  - Unit coverage for schedule/cancel/coalesce/disabled scenarios.
- Added UI controls for automatic lifecycle management:
  - `Enable Automatic Hook Management` (default off).
  - `Automatic Hook Reinstall Delay (ms)` (default `250`).

## 2026-12-08 Local media OSD implementation update
- Implemented reusable WPF local media on-screen display (OSD) window for local action outcomes.
- OSD is non-activating and non-interactive by design:
  - `WindowStyle=None`, `ResizeMode=NoResize`, `AllowsTransparency=True`, `ShowActivated=False`, `ShowInTaskbar=False`, `Topmost=True`.
  - Native extended styles applied before first display: `WS_EX_NOACTIVATE`, `WS_EX_TOOLWINDOW`, `WS_EX_TRANSPARENT`.
  - Display uses non-activating native show/position behavior.
- OSD uses a single reusable window instance; no per-event window recreation.
- OSD visual resources are separated from implementation in `Overlay/LocalMediaOverlayResources.xaml` and include vector geometries for:
  - volume low/medium/high/muted,
  - play/pause,
  - next/previous,
  - stop.
- OSD trigger policy:
  - Show only for successful, executed `RawInput` local action dispatch results.
  - Do not show for suppressed key events, release reports, policy rejections, queue failures, or duplicate-skipped requests.
  - Manual dispatch test buttons do not trigger OSD.
- Monitor-aware placement:
  - Uses foreground window handle captured at media-action request time.
  - Resolves monitor from that handle (`MonitorFromWindow`) and target work area (`GetMonitorInfo`).
  - Re-evaluates monitor on every OSD request.
  - Falls back to nearest/primary monitor when needed.
  - Positions centered near bottom with a default 64 DIP bottom margin.
  - Clamps within target work area; supports multi-monitor, negative coordinates, and per-window DPI scaling.
- Volume OSD behavior:
  - For `VolumeUp`, `VolumeDown`, `Mute`, reads back actual endpoint state after execution via `GetStateAsync`.
  - Displays actual volume percentage + mute state and icon selected from the readback state.
- Play/Pause result clarity:
  - GSMTC play/pause result message now includes observed resulting status (`Playing`, `Paused`, `Stopped`, or `Toggled`) when available.

## 2026-12-08 Local media OSD dismissal regression fix
- Root cause identified:
	- Primary root cause was incorrect Win32 `ShowWindow` return-value handling in overlay presentation.
  - `ShowWindow` was treated as boolean success/failure, but a `0` return is valid and means the window was previously hidden.
  - For hidden→visible presentations this triggered an exception path (`ShowWindow failed with Win32 error 0`) before fade/timer restart completed.
  - Visible→visible updates were unaffected because `ShowWindow` commonly returned nonzero when already visible.
- Remediation implemented:
	- Corrected `ShowWindow` interop to `int` return and removed failure checks based on `0` return.
  - Added explicit visibility verification via `IsWindowVisible` after `ShowWindow` invocation.
  - Added testable `OverlayNativeShowPolicy` to codify Win32 return-value semantics.
  - Added `OverlayLifecycleController` in Core to own generation, visibility phase, timer activity, and fade completion staleness checks.
  - Refactored presenter to call a common timer-restart path for every presentation request (hidden, visible, fading-in, fading-out).
  - Added explicit cancellation of prior opacity animations on new presentation requests.
  - Added generation-guarded fade completion handling so stale callbacks cannot hide or modify newer presentations.
  - Ensured timeout path always leads to fade-out + `Window.Hide()` (or immediate hide when animations are disabled).
	- Added `Enable Overlay Animations` checkbox (default enabled) to control overlay fade-in/fade-out behavior at runtime.
  - Preserved single-window reuse, non-activation, click-through and monitor positioning behavior.
- Added lifecycle diagnostics:
  - presentation request with generation and visibility before/after,
  - timer start/stop/tick,
  - fade-in start/completion,
  - fade-out start/cancel/completion,
  - window hide events.
- Added regression unit coverage for:
  1. Hidden → show → timeout → fade-out → hidden.
  2. Visible → update → timeout → fade-out → hidden.
  3. Repeated hidden/show/hide cycles.
  4. New presentation during fade-in.
  5. New presentation during fade-out.
  6. Repeated presentation requests extending dismissal timeout.
  7. Animations-disabled timeout behavior.
  8. `ShowWindow` return semantics (`0` return continues when window becomes visible).

## 2026-12-08 GSMTC session diagnostics and media-session panel update
- Investigated local media playback incompatibility where `PlayPause` dispatch could return `No active media session` while local audio playback was present.
- Added detailed GSMTC diagnostics to distinguish discovery/selection failure modes:
  - Session manager initialization start/success/failure.
  - Registered session count (`GetSessions`).
  - Current session result (`GetCurrentSession`).
  - Per-session source app id, playback status, supported controls, title/artist/album metadata.
  - Selected session and reason (`CurrentSession` policy retained).
  - `CurrentSessionChanged` and `SessionsChanged` notifications.
  - Session discovery/metadata exceptions.
- Session-lifetime behavior:
  - Session manager is initialized once and event subscriptions are tracked.
  - Action execution resolves current session at execution time (no stale session caching).
  - Session manager events are unsubscribed and resources disposed on shutdown.
- Added UI diagnostics panel:
  - `Local media sessions` section with `Refresh Media Sessions` button.
  - Displays all registered sessions and highlights current session.
  - Shows playback status, title/artist/album and supported actions.
  - Panel refreshes on manual request and on GSMTC session-change notifications.
- Preserved existing dispatch behavior:
  - Kept current-session-only action dispatch policy.
  - Did not introduce fallback dispatch to arbitrary sessions.
  - Did not modify Raw Input, keyboard hook, volume control, or overlay lifecycle behavior.

## 2026-12-08 Experimental WM_APPCOMMAND diagnostics update
- Manual finding prior to this update: Pandora desktop app exposes no registered GSMTC session while running; Foobar2000 continues to work through GSMTC.
- Added `Application Media Commands` diagnostic panel for targeted WM_APPCOMMAND experiments:
  - Enumerates top-level windows with `EnumWindows` and displays title, process name, PID, HWND, class name, visibility.
  - Excludes LocalMediaController process windows and known RDP client windows (`msrdc`, `mstsc`).
  - Supports manual refresh and explicit user selection of a target window.
- Added experimental command buttons (manual, targeted only):
  - Play/Pause, Play, Pause, Next Track, Previous Track, Stop.
- Message delivery implementation:
  - Uses `SendMessageTimeout` with `SMTO_ABORTIFHUNG` and bounded timeout.
  - Encodes APPCOMMAND in high word of `lParam`.
  - Executes dispatch off UI thread.
  - Does not activate/restore/minimize target windows and does not change foreground window intentionally.
- Added diagnostics for each send attempt:
  - Target HWND/process/PID/class.
  - Command name and numeric value.
  - SendMessageTimeout returned state.
  - Message result value.
  - Elapsed execution time.
  - Native timeout/error when applicable.
  - Foreground window before/after dispatch.
  - Logs explicitly distinguish message delivery from confirmed playback execution.
- Scope preserved:
  - No integration with automatic media dispatcher.
  - No broadcast to all windows.
  - No automatic app targeting.
  - No SendInput/synthetic keyboard fallback.

## 2026-12-08 Experimental shell/appcommand and synthetic media diagnostics update
- Manual finding before this update:
  - Pandora does not expose GSMTC sessions.
  - Pandora responds to physical next/previous while Notepad has focus.
  - Targeted WM_APPCOMMAND to selected Pandora top-level window did not show visible playback response.
- Added Experiment 1 extensions (shell media commands):
  - Application Media Commands panel now supports target mode selection:
	- Selected window
	- Shell window (`GetShellWindow`)
	- SendInput synthetic
  - Existing bounded `SendMessageTimeout` delivery path reused.
  - Diagnostics include mechanism, target HWND/process/class, message result, elapsed time, and foreground before/after.
  - Delivery logs continue to distinguish message delivery from confirmed playback execution.
- Added Experiment 2 synthetic media-key diagnostics:
  - Added SendInput path for:
	- `VK_MEDIA_PLAY_PAUSE`
	- `VK_MEDIA_NEXT_TRACK`
	- `VK_MEDIA_PREV_TRACK`
	- `VK_MEDIA_STOP`
  - Sends key-down + key-up with application marker in `KEYBDINPUT.dwExtraInfo`.
  - Keyboard hook now logs `dwExtraInfo` and identifies app-generated synthetic events.
  - Added synthetic hook handling option:
	- Apply normal suppression policy (default)
	- Always pass through
	- Always suppress
  - Existing handling for other injected events remains unchanged.
- Added Experiment 3 delayed execution:
  - Configurable command delay (default 5 seconds) to allow focus switch before command execution.
  - Command execution remains off UI thread and does not intentionally change foreground.
- Added synthetic feedback-loop protection:
  - Raw Input media-action candidate path now correlates recent app-generated synthetic media virtual keys and skips matching candidates within a bounded window.
  - Skip decisions are explicitly logged.
- Scope preserved:
  - No automatic invocation of synthetic keys from physical keys.
  - No temporary hook disable.
  - No WM_APPCOMMAND broadcast.
  - No change to existing GSMTC, volume, overlay, or core suppression architecture.

## 2026-12-08 Experimental WM_HOTKEY posting diagnostics update
- Added WM_HOTKEY diagnostic controls in Application Media Commands panel:
  - Editable target HWND (hex/decimal), registration ID, modifier flags, media virtual key selector.
  - Live preview of encoded `wParam` and `lParam` values in hex.
  - `Post WM_HOTKEY` command button.
- Reused delayed execution control for WM_HOTKEY posting so experiments can be triggered before switching focus to Windows App.
- WM_HOTKEY posting implementation:
  - Uses `PostMessage(WM_HOTKEY)` with:
	- `wParam` = registration ID,
	- `lParam` = low-word modifiers + high-word virtual key.
  - Validates target HWND with `IsWindow` before posting.
  - Executes post operation off UI thread.
  - Logs target HWND/process/class, parameters, post result, native error and foreground before/after.
  - Explicitly treats successful posting as delivery only, not confirmed playback execution.
- Extended window discovery diagnostics:
  - Optional inclusion of hidden windows.
  - Optional inclusion of child windows.
  - Optional inclusion of message-only windows.
  - Added process-name and PID filtering.
  - Window rows now include class, caption, parent HWND and visibility.
- Scope preserved:
  - No new global hotkey registration.
  - No keyboard injection required for WM_HOTKEY path.
  - No broadcast WM_HOTKEY posting.
  - No automatic media-dispatch integration or app-specific hardcoding.

### Automated validation (Phase 4 update)
- `dotnet build LocalMediaController.slnx` — passed.
- `dotnet test` (`Project=LocalMediaController.Tests`) — passed, 52 tests, 0 failures.

### Manual validation required (gate)
- Validate on local machine with `msrdc` and/or `mstsc` focused:
  1. Enable `KeyboardHook`, `Suppress Media Keys`, and `Enable Automatic Hook Management`.
  2. Switch between non-RDP and RDP foreground windows.
  3. Confirm lifecycle diagnostics show schedule/cancel/coalesce/reinstall transitions.
  4. Confirm reinstall is skipped when foreground changes before timer fires.
  5. Confirm local media action behavior remains unchanged from Phase 3 policy.
- Do not mark Phase 4 verified until these manual checks are completed by the user.

### Manual validation required (OSD)
- Validate with `msrdc` and/or `mstsc` focused while suppression + local actions are enabled:
  1. Trigger each supported local action (`VolumeUp`, `VolumeDown`, `Mute`, `Next`, `Previous`, `PlayPause`, `Stop`).
  2. Confirm OSD appears only when the local action executes successfully.
  3. Confirm no OSD appears for release/duplicate/rejected paths.
  4. Confirm OSD appears on the monitor containing the foreground RDP window.
  5. Confirm OSD does not steal focus or interrupt keyboard capture.
  6. Confirm volume OSD values reflect post-action readback, not requested delta.
- Preserved existing Raw Input diagnostics path and registration behavior.
- Added `KeyboardHook` experimental capture (`WH_KEYBOARD_LL`) with runtime enable/disable, media/volume VK filtering, key down/up, scan code, hook flags and timestamps.
- Added `DirectHid` experimental capture with HidSharp:
  - Enumerates consumer-control HID collections (`UsagePage=0x0C`, `Usage=0x01`).
  - Supports device selection and open/close of asynchronous report reading.
  - Logs report hex and decoded usages where parser information is available.
  - Reports open/read failures (including access denied) via diagnostics/status without process crash.
- Updated UI with independent mechanism toggles (`RawInput`, `KeyboardHook`, `DirectHid`) and DirectHid device controls.
- Added per-event capture-source tagging and foreground process/title context to diagnostic entries.
- Clipboard export and bounded event log behavior remain intact.

## Manual validation gate (required)
- Validate all three mechanisms while Windows App Remote Desktop is maximized and focused, then in full-screen mode.
- Record which mechanisms continue receiving media events per device and focus state.
- Stop before Phase 3; no media action dispatch or suppression is implemented in this update.

## 2026-12-07 HID decode correction update
- Confirmed captured HID reports for `VID_3434 PID_0161` while delivery remained `RIM_INPUTSINK` and input type `RIM_TYPEHID`:
  - `04E900` volume up, `04EA00` volume down, `04B600` previous, `04CD00` play/pause, `04B300` fast forward, `04B500` next, `040000` release.
- Fixed generic HID decoding:
  - Corrected HID parser success semantics to `HIDP_STATUS_SUCCESS (0x00110000)`.
  - Added `HidP_GetCaps`, `HidP_GetButtonCaps`, `HidP_GetValueCaps` and `HidP_GetUsages` status diagnostics in hexadecimal.
  - Added capability summary logging (usage page/usage, input report length, button/value caps counts).
  - Improved usage-list sizing and retry when `HIDP_STATUS_BUFFER_TOO_SMALL` is returned.
  - Kept full report parsing (including report ID).
- Added scoped fallback parser only for `VID_3434/PID_0161` report format (`reportId=0x04`, length 3, little-endian consumer usage).
- Zero usage is now logged as release/no active usage, not a media action.
- Added unit tests for all captured reports and release handling.

### Automated validation (HID decode update)
- `run_build` (solution build) — passed.
- `dotnet test tests\LocalMediaController.Tests\LocalMediaController.Tests.csproj -c Debug --no-build` — passed, 26 tests, 0 failures.

### Manual validation required (next)
- Re-run with media-only filter enabled and confirm decoded consumer events are visible for the captured device.
- Validate `040000` appears as release/no active usage.
- Validate behavior with Windows App maximized and full-screen; copy sanitized diagnostics into this file.

## 2026-12-07 keyboard hook troubleshooting update
- Added KeyboardHook runtime diagnostic option to capture all keys (not only media VKs) so hook callback delivery can be verified explicitly.
- Added first-callback status signal and per-event classification (`TrackedMediaVk` or `NonMediaVk`) in KeyboardHook log lines.

## 2026-12-07 manual finding and hook-reinstall diagnostics update
- Manual validation confirms `WH_KEYBOARD_LL` callback delivery when capture-all mode is enabled and a normal local application has focus.
- Manual validation confirms no keyboard hook events while Microsoft Windows App (`msrdc.exe`) is maximized and focused, even as Raw Input continues to receive consumer HID reports.
- Added keyboard hook reinstallation diagnostics to investigate ordering/timing effects without stealing focus:
  - Added **Reinstall Keyboard Hook** button.
  - Added configurable delayed reinstall (default `5` seconds).
  - Reinstall runs on the same UI thread that owns the hook and message loop.
  - Reinstall timer does not activate the diagnostic window.
  - Lifecycle logging now records install/uninstall timestamps, hook/module handles, and Win32 errors.
  - Reinstall logs include foreground process context at schedule/start time.
  - Added callback invocation counter display (`Hook callbacks=...`) independent of event filtering.

## 2026-12-07 keyboard hook suppression experiment update
- Manual validation confirms delayed reinstallation of `WH_KEYBOARD_LL` while `msrdc.exe` is maximized/focused restores media key callback delivery.
- Observed media VK events after reinstall: `VK_VOLUME_UP (0xAF)` and `VK_VOLUME_DOWN (0xAE)`.
- Observed scan code: `0x00`.
- Observed flags:
  - key-down `0x11` (`LLKHF_EXTENDED | LLKHF_INJECTED`)
  - key-up `0x91` (`LLKHF_EXTENDED | LLKHF_INJECTED | LLKHF_UP`)
- Implemented experimental suppression (default OFF):
  - `Suppress Media Keys` checkbox (off by default).
  - `RDP Foreground Only` checkbox (on by default).
  - Suppression applies only to tracked media VK events and returns nonzero from the low-level hook callback for both down/up.
  - `LLKHF_INJECTED` events are still eligible for suppression.
  - Ordinary keyboard input is never suppressed.
  - Per-media-event diagnostics now include suppress/pass decision and reason (`SuppressionDisabled`, `ForegroundNotRdpClient`, `SuppressedRdpForeground`, `SuppressedGlobal`) plus hook foreground process name.

## 2026-12-08 full-screen RDP eligibility policy update
- Implemented shared interception eligibility policy across:
  - low-level keyboard hook suppression,
  - Raw Input automatic local action dispatch,
  - automatic keyboard hook lifecycle policy.
- Added `Require Full-Screen RDP Window` option (default `True`) and persisted user setting.
- Revised RDP-only policy behavior:
  - Non-RDP foreground: no suppression, no automatic dispatch.
  - RDP normal/maximized/minimized: no suppression, no automatic dispatch.
  - RDP full-screen: suppression + automatic dispatch enabled (subject to existing local-action/suppression toggles).
- Added full-screen classifier and runtime snapshot monitoring:
  - resolves foreground to root window,
  - excludes minimized windows via `IsIconic`,
  - evaluates `DWMWA_EXTENDED_FRAME_BOUNDS` with `GetWindowRect` fallback,
  - compares against monitor bounds (not working area) with tolerance,
  - supports virtual desktop spanning for multi-monitor full-screen sessions,
  - includes guard against auto-hide taskbar maximized misclassification.
- Added location-change refresh path (`EVENT_OBJECT_LOCATIONCHANGE`) for eligibility transitions without foreground changes.
- Added interception diagnostics including foreground/root HWND, process+PID, class, style/exstyle, zoomed/iconic flags, window/frame/monitor/work/virtual bounds, full-screen reason, and final eligibility decision/reason.
- Added/updated tests for full-screen policy/classifier/lifecycle transition behavior.

### Automated validation (2026-12-08)
- `dotnet build LocalMediaController.slnx` — passed.
- `dotnet test tests\LocalMediaController.Tests\LocalMediaController.Tests.csproj -c Debug` — passed, 124 tests, 0 failures.

### Manual validation required (gate)
- Run locally with physical media keys and Windows App (`msrdc`) in each state:
  1. Non-RDP foreground window: verify media actions execute exactly once via native Windows handling; no custom overlay from automatic interception.
  2. RDP normal windowed: verify no suppression and no automatic local dispatch.
  3. RDP maximized (not full-screen): verify no suppression and no automatic local dispatch.
  4. Enter RDP full-screen: verify suppression + automatic local dispatch become active.
  5. Exit full-screen back to maximized/normal without focus change: verify suppression/automatic dispatch become inactive immediately.
  6. Repeat full-screen toggle transitions multiple times without changing foreground focus.
  7. Validate volume up/down/mute and play/pause/next/previous/stop in each state.
  8. Verify native and custom overlays are not duplicated in non-eligible states.
  9. Verify multi-monitor full-screen behavior (including negative monitor coordinates if available).
  10. Verify manual local action buttons and experimental command buttons still work regardless of eligibility state.
- Stop after these checks for user confirmation before any further phase changes.

## 2026-12-09 experimental Windows-key shortcut capture update
- Added experimental option `Capture Windows Key Shortcuts` (default off), persisted as user setting.
- Added dedicated Core shortcut capture state machine with:
  - Windows-key-first start requirement (`VK_LWIN` or `VK_RWIN`),
  - key-down/key-up physical state tracking,
  - suppression-release latch/drain behavior,
  - recognition of multiple primary keys while Windows key remains held,
  - auto-repeat suppression,
  - injected-event capture-start guard,
  - normalized shortcut representation + readable shortcut names.
- Integrated shortcut capture into existing `WH_KEYBOARD_LL` path (no additional hook), while preserving media-key handling on existing policy path.
- Added shortcut diagnostics/status UI section showing:
  - capture enabled,
  - eligibility,
  - capture state,
  - pressed modifiers,
  - suppressed keys,
  - last recognized shortcut,
  - recognition count.
- Extended keyboard hook diagnostics for ordinary keys with:
  - extended-key and injected flags,
  - capture state before/after,
  - modifier/suppressed-key snapshots,
  - recognized shortcut details.
- No command execution was implemented in this phase.

### Automated validation (2026-12-09)
- `dotnet build LocalMediaController.slnx` — passed.
- `dotnet test tests\LocalMediaController.Tests\LocalMediaController.Tests.csproj -c Debug` — passed, 144 tests, 0 failures.

### Manual validation required (gate)
- Enable `Capture Windows Key Shortcuts` and keep existing full-screen RDP eligibility requirements active.
- Validate qualifying sequences (Windows-key-first):
  1. `Win+E`
  2. `Win+Ctrl+1`
  3. `Win+Shift+S`
  4. `Win+Ctrl+Alt+F12`
  5. `Win+Left`
  6. `Win+NumPad1`
- Validate nonqualifying sequences are not captured/suppressed:
  1. `Ctrl+Win+1`
  2. `Shift+Win+S`
  3. `Alt+Win+F4`
  4. `Ctrl+C`
  5. `Alt+Tab`
- Validate release-drain behavior:
  - release primary before/after Windows key,
  - disable feature mid-sequence,
  - exit full-screen/lose eligibility mid-sequence,
  - confirm outstanding suppressed key-up events are drained and no stuck modifiers remain.
- Validate media key behavior remains unchanged:
  - existing media interception/dispatch still works,
  - no duplicate media actions,
  - no accidental suppression of media keys by shortcut feature.
- Stop after these checks for user confirmation before command-mapping/execution phase work.

## 2026-12-09 automatic hook management extension (shortcut hook-ordering follow-up)
- Manual validation feedback identified a hook-ordering issue: after entering eligible full-screen RDP, Windows-key shortcut capture callbacks could remain delayed until a manual hook reinstall occurred.
- Extended automatic hook lifecycle policy and orchestration to schedule reinstall when hook demand becomes active while already eligible, not only on foreground root change.
- Defined hook demand as either:
  - `Suppress Media Keys` enabled, or
  - `Capture Windows Key Shortcuts` enabled.
- Added demand-aware lifecycle behavior:
  - schedule on eligible RDP foreground transitions,
  - schedule on demand-off→on transition for unchanged eligible foreground,
  - cancel pending reinstall when demand turns off or eligibility is lost,
  - preserve duplicate/coalesced foreground behavior for unchanged state.
- Added reinstall safety deferral:
  - when shortcut capture is active/draining or suppressed key releases remain outstanding, scheduled reinstall is deferred and rescheduled.
- Extended lifecycle diagnostics to include trigger reason, demand flags, request id, and keyboard hook generation transitions.

### Automated validation (2026-12-09 hook-ordering follow-up)
- `dotnet test tests\LocalMediaController.Tests\LocalMediaController.Tests.csproj -c Debug` — passed, 149 tests, 0 failures.

### Manual validation required (gate)
- Validate with `Enable Automatic Hook Management` on, in full-screen eligible RDP:
  1. Enable `Capture Windows Key Shortcuts` while already eligible and confirm automatic lifecycle logs show demand-enable scheduling/reinstall without manual reinstall button.
  2. Enter/exit full-screen without focus loss and confirm schedule/cancel behavior remains correct.
  3. Trigger Windows-key-first sequence and confirm deferral logs appear if reinstall would occur mid-capture, followed by completion after releases drain.
  4. Confirm media-key suppression/dispatch behavior remains unchanged from prior validated path.
- Stop after these checks for user confirmation before any further phase changes.

## 2026-12-08 WM_HOTKEY Pandora discovery diagnostics update
- Extended the experimental WM_HOTKEY diagnostics panel with **Find Pandora Window**.
- Added Pandora-focused window discovery that enumerates windows for Pandora processes across:
  - top-level windows,
  - child windows,
  - message-only windows,
  - hidden windows.
- Captured and surfaced/logged per-window diagnostics for:
  - HWND,
  - process name + PID,
  - thread ID,
  - class,
  - caption,
  - parent HWND,
  - owner HWND,
  - first child HWND,
  - style/exstyle,
  - visibility.
- Implemented initial Pandora receiver criteria exactly as requested:
  - process name `Pandora` (case-insensitive),
  - class `Chrome_WidgetWin_0`,
  - empty caption,
  - no owner window,
  - no child windows.
- Discovery behavior:
  - exactly one match: auto-populates WM_HOTKEY target HWND,
  - multiple matches: lists candidates for manual selection and does not auto-select,
  - zero matches: logs all discovered Pandora windows with full properties to aid investigation.
- Retained manual HWND entry and selection-driven HWND population for Spy++ comparison workflows.
- Preserved delayed WM_HOTKEY execution and existing experimental posting flow for foreground-focus testing.
- Kept this strictly diagnostic/experimental; no integration into automatic media action dispatch.

### Automated validation (WM_HOTKEY Pandora discovery)
- `dotnet build LocalMediaController.slnx` — passed.
- `run_tests` (`Project=LocalMediaController.Tests`) — passed, 87 tests, 0 failures.

### Manual validation required (gate)
- Validate on local machine with Pandora and Spy++:
  1. Use **Find Pandora Window** and record discovered/selected HWND.
  2. Confirm discovered target HWND matches the Spy++ WM_HOTKEY receiver HWND.
  3. Test delayed posting while Windows App has foreground focus using confirmed mappings:
	 - Play/Pause: `id=0`, `modifiers=0`, `VK=0xB3`, expected `lParam=0x00B30000`.
	 - Next Track: `id=1`, `modifiers=0`, `VK=0xB0`, expected `lParam=0x00B00000`.
	 - Previous Track: `id=2`, `modifiers=0`, `VK=0xB1`, expected `lParam=0x00B10000`.
  4. If multiple candidates are shown, manually select one candidate and repeat tests; do not assume equivalence.
  5. If no criteria match occurs, use logged Pandora window properties for follow-up refinement.
- Do not integrate Pandora WM_HOTKEY routing into automatic dispatch until these manual checks are completed.

## 2026-12-08 Pandora style-predicate refinement update
- Manual validation identified two Pandora candidates that matched process/class/caption/owner/child criteria but diverged by style/exstyle.
- Refined the Pandora receiver predicate to add bitmask checks using unsigned 32-bit style values read from `GWL_STYLE` and `GWL_EXSTYLE`:
  - require `WS_CAPTION` composite bits (`(style & 0x00C00000) == 0x00C00000`),
  - reject `WS_POPUP` (`(style & 0x80000000) != 0`),
  - reject `WS_EX_TOOLWINDOW` (`(exStyle & 0x00000080) != 0`).
- Predicate intentionally does **not** require `WS_VISIBLE` and does not include transient state exclusions (`WS_MINIMIZE`, `WS_MAXIMIZE`, `WS_DISABLED`).
- Discovery diagnostics now emit an explicit decision reason (`Accepted` or `Rejected:<reason>`) for every evaluated Pandora window candidate.
- Added testable Core helper for Pandora candidate evaluation and selection to keep style-mask logic deterministic and unit-testable.

### Automated validation (Pandora style predicate)
- `dotnet build LocalMediaController.slnx` — passed.
- `run_tests` (`Project=LocalMediaController.Tests`) — passed, 93 tests, 0 failures.

### Manual validation required (gate)
- Re-run **Find Pandora Window** with current Pandora build and confirm only the expected style/exstyle window remains eligible.
- Validate WM_HOTKEY posting for all three mappings against the discovered HWND while Windows App has foreground focus.
- Keep dispatcher integration disabled pending this manual confirmation.

## 2026-12-07 registration investigation update (ERROR_INVALID_PARAMETER)
- Investigated Win32 error 87 from `RegisterRawInputDevices` and focused on the existing Phase 1 registration path.
- Confirmed `RAWINPUTDEVICE` managed layout uses `USHORT, USHORT, DWORD, HWND` field mapping (`ushort, ushort, uint, IntPtr`).
- Added runtime size validation and status output for `Marshal.SizeOf<RAWINPUTDEVICE>()`; expected 16 bytes on x64.
- Added explicit nonzero `HWND` checks in `OnSourceInitialized` and `RawInputManager.Register` to ensure registration happens after handle creation.
- Kept initial registration flags to `RIDEV_INPUTSINK | RIDEV_DEVNOTIFY` only.
- Changed registration from one multi-device call to two single-device calls (keyboard then consumer control) to isolate failures per device class.
- Added per-registration status logging with usage page, usage, flags, hwnd, cbSize, success, and Win32 error.

### Automated validation (this update)
- `run_build` (solution build) — passed.
- `run_tests` with Visual Studio Test Explorer project filter — completed with 0 discovered tests in this environment.
- `dotnet test tests\LocalMediaController.Tests\LocalMediaController.Tests.csproj -c Debug` — passed, 18 tests, 0 failures.

### Manual validation still required
- Re-run the WPF app and capture the new per-device registration status lines.
- Confirm which specific registration (0x01/0x06 or 0x0C/0x01) fails if error 87 persists.

### Follow-up fix
- Corrected `RIDEV_DEVNOTIFY` constant from `0x00000001` to `0x00002000` (`0x00000001` is `RIDEV_REMOVE`).
- This resolves the invalid flag combination that caused `RegisterRawInputDevices` to fail with Win32 error 87 for keyboard registration.

### Follow-up stability fix
- Investigated immediate process termination after successful registration; repro exit code was `-1073740940` (`0xC0000374`, heap corruption).
- Corrected `RIDI_DEVICE_NAME` buffer allocation in `GetDevicePath`: size returned by Win32 is UTF-16 character count, so allocation must be `size * sizeof(char)` bytes.
- Updated string extraction to use explicit character length (`size - 1`) to avoid over-read ambiguity.

### Validation (stability fix)
- `run_build` (solution build) — passed.
- `dotnet test tests\LocalMediaController.Tests\LocalMediaController.Tests.csproj -c Debug --no-build` — passed, 18 tests, 0 failures.
- `dotnet run --project src\LocalMediaController\LocalMediaController.csproj -c Debug` launched and remained running (no immediate crash observed during startup window); process then manually stopped.
