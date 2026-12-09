# Specification

## Goal and constraints
Control local master volume, mute, next/previous track and play/pause without leaving full-screen RDP or changing its Windows-key forwarding settings. Preserve ordinary keyboard behavior. Raw Input background delivery during RDP capture is a hypothesis to test, not a guaranteed capability. Receiving an event does not consume it or prevent remote delivery.

## Architecture
Create LocalMediaController.slnx with src/LocalMediaController (WPF executable), src/LocalMediaController.Core (testable logic), and tests/LocalMediaController.Tests. Target net10.0-windows10.0.19041.0 for Windows-specific code; use net10.0 for platform-independent logic where practical. Use a simple code-behind or MVVM approach, with native interop isolated from UI. No administrator privileges, driver, network service or synthetic input by default.

## Phase 1 — diagnostic application
- Create a visible WPF diagnostic window. On SourceInitialized obtain HWND and attach an HwndSource hook. Register Raw Input via RegisterRawInputDevices for keyboard (usage page 0x01, usage 0x06) and consumer control (0x0C, 0x01), using RIDEV_INPUTSINK and RIDEV_DEVNOTIFY with the local HWND. Check return values and Win32 errors. Do not use RIDEV_NOLEGACY or install keyboard hooks in this phase. Registration is process-wide per device class; centralize ownership.
- Handle WM_INPUT and WM_INPUT_DEVICE_CHANGE. Use GetRawInputData with correct two-pass sizing, pointer-sized fields, native structure alignment and bounds checking; preserve default window processing/cleanup. Handle keyboard make/break, virtual key, scan code and flags. For RAWHID respect dwSizeHid and dwCount; do not assume fixed report sizes or that report bytes directly encode usage IDs.
- Enumerate devices with GetRawInputDeviceList and GetRawInputDeviceInfo; show device handle, path, type and available VID/PID. Retrieve HID preparsed data (RIDI_PREPARSEDDATA), use HidP_GetCaps and appropriate HidP_GetUsages/GetUsageValue parsing per report and collection. Handle unsupported reports gracefully. Log raw HID report hex when decoding is unavailable. Cache device metadata and invalidate on removal.
- Display timestamp, foreground/background delivery (RIM_INPUT/RIM_INPUTSINK), device identity, usage page/usage or keyboard VK, press/release and report details. Include clear, pause, filter by device/type, and copy diagnostics. Use bounded logs and batched UI updates. Default to media-only display; enable ordinary keyboard diagnostics explicitly for short tests. Never record typed text, persist keyboard logs automatically, or send telemetry. Provide registration status and errors.
- Recognize candidate consumer usages: next 0xB5, previous 0xB6, stop 0xB7, play/pause 0xCD, mute 0xE2, volume up 0xE9, volume down 0xEA. Also observe VK_MEDIA_NEXT_TRACK (0xB0), VK_MEDIA_PREV_TRACK (0xB1), VK_MEDIA_STOP (0xB2), VK_MEDIA_PLAY_PAUSE (0xB3), VK_VOLUME_MUTE (0xAD), VK_VOLUME_DOWN (0xAE), VK_VOLUME_UP (0xAF). Do not assume every keyboard exposes both paths.
- Unregister on shutdown using RIDEV_REMOVE with null target, remove window hook and release native resources. Test report bounds and mapping logic. Build and test before handing off.

## Phase 2 — manual feasibility gate
Run locally. Test media keys with diagnostic window focused, another local app focused, RDP windowed, and RDP full-screen with Windows combinations sent to remote. Repeat for each available media device. Record whether events arrive, device identity, duplicates, press/release, repeats, and whether local or remote media/volume already changes. Use non-sensitive test keys only. Test reconnect and device unplug/replug. Copy only relevant sanitized diagnostics into STATUS.md. If no usable background events arrive, stop and investigate alternative device/USB serial approaches; do not claim Raw Input works. If remote side also reacts, record that separately; do not treat receipt as suppression. Obtain user approval before Phase 3.

### Phase 2 experimental diagnostics extension
- Verified result: Raw Input background delivery can work while Microsoft Windows App Remote Desktop is maximized and focused for compatible media HID devices.
- Add independent experimental capture mechanisms for comparison, with no suppression and no media actions:
  - `KeyboardHook` using `WH_KEYBOARD_LL`, runtime enable/disable, logging only media/volume VK down/up, scan code, hook flags and timestamps.
  - `DirectHid` using HidSharp, consumer-control device enumeration (`UsagePage=0x0C`, `Usage=0x01`), selectable open/read, raw report hex logging and decoded usages where available.
- Every event line must identify capture source (`RawInput`, `KeyboardHook`, `DirectHid`) and include current foreground process/title.
- Treat this as diagnostic-only evidence gathering. Do not suppress input and do not dispatch local media actions in Phase 2.
- HID decoder requirements for Phase 2 diagnostics:
  - Validate `RIDI_PREPARSEDDATA` query/read lifecycle and free native buffers after parsing.
  - Treat HID parser return values as `HIDP_STATUS_*` codes (`HIDP_STATUS_SUCCESS = 0x00110000`), not `0`.
  - Validate and log `HidP_GetCaps`, `HidP_GetButtonCaps`, `HidP_GetValueCaps`, and `HidP_GetUsages` statuses in hex when decoding fails.
  - Include HID capability summaries (usage page/usage, report length, button/value caps counts) in diagnostics.
  - Pass full input reports including report ID into parser calls.
  - Treat consumer usage `0x0000` as release/no active usage, not a media action.

## Phase 3 — local actions
Use NAudio Core Audio MMDeviceEnumerator and default render endpoint (Role.Multimedia) for master volume and mute; resolve endpoint on each action or track endpoint changes. Clamp scalar volume to 0–1; default step 0.02, configurable later. Dispose resources. Use Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync and GetCurrentSession, TrySkipNextAsync, TrySkipPreviousAsync, TryTogglePlayPauseAsync (optionally stop). Handle missing sessions, unsupported commands, false returns and exceptions. Allow explicit local session selection later. Never SendInput or post synthetic keyboard messages. Add manual action buttons for independent API tests. Serialize actions and avoid blocking the UI thread. Trigger on press transitions, allow controlled volume repeat, and avoid double firing from keyboard/HID duplicate reports; derive deduplication from observed hardware, not arbitrary assumptions. Keep action dispatch disabled by default until diagnostic validation; test for existing local handling causing double changes.

### Phase 3 implementation policy (current)
- Raw Input is the only hardware input source allowed to request local media actions.
- KeyboardHook remains suppression/diagnostic only.
- DirectHid remains diagnostic only.
- Dispatch gating for Raw Input requests:
  - `Enable Local Media Actions` must be on.
  - Media suppression must be enabled.
	- Foreground process must be recognized RDP client (`msrdc`/`mstsc`).
  - When `Require Full-Screen RDP Window` is enabled (default), the foreground RDP root window must be classified as full-screen.
- Release reports (`usage=0x0000`) must not dispatch actions.
- Non-volume action duplicates should be suppressed; repeated volume up/down events should remain dispatchable.
- Dispatch execution must occur outside hook callback and Raw Input message handler.
- Remaining limitation: suppression success has been observed after delayed hook reinstall, but hook precedence is not guaranteed in every timing state.

### Phase 3 interception eligibility (RDP full-screen policy)
- Foreground RDP detection alone is insufficient for automatic interception because non-full-screen Windows App foreground can still process local media keys natively, causing duplicate local effects when Raw Input also dispatches actions.
- Interception eligibility must be evaluated through one shared policy used by:
  - low-level keyboard hook suppression,
  - Raw Input automatic local action dispatch,
  - automatic keyboard hook lifecycle scheduling.
- With `RDP Foreground Only` enabled and `Require Full-Screen RDP Window` enabled, tracked media keys are intercepted only when the foreground RDP window is full-screen.
- Full-screen classification requirements:
  - resolve foreground HWND to top-level root,
  - exclude minimized windows (`IsIconic`),
  - inspect `DWMWA_EXTENDED_FRAME_BOUNDS` with `GetWindowRect` fallback,
  - compare against monitor bounds (not work area) and allow small pixel tolerance,
  - support negative coordinates and virtual desktop spanning for multi-monitor full-screen sessions,
  - treat maximized/zoomed state as diagnostic only and never sufficient evidence of full-screen.
- Auto-hide taskbar edge case guard: if a window is zoomed and monitor work area equals monitor bounds, do not classify by monitor-bounds match alone as full-screen.
- Window-state eligibility updates must not rely only on foreground-change events. Location/state transitions on the same foreground root window must refresh eligibility promptly.

## Phase 4 — optional suppression experiment
Only after user approval. Evaluate WH_KEYBOARD_LL for observed media VKs, narrowly scoped and disabled by default. Raw Input cannot suppress events; low-level hooks cannot reliably identify the physical device and may not intercept all consumer HID paths or precede RDP capture. Keep callbacks fast, forward unrelated input, unhook on exit and provide a fail-open disable mechanism. Never suppress ordinary keys. Verify remote and local behavior independently; if unreliable, document limitation and leave disabled. Do not install drivers or change system policy.

## Phase 4 experimental extension — Windows-key shortcut capture (current)
- Add experimental option `Capture Windows Key Shortcuts` (default off).
- Shortcut capture activation is independent from media suppression toggles and dispatch toggles.
- Eligibility to start capture reuses existing full-screen RDP interception eligibility snapshot.
- Capture behavior is implemented only in existing `WH_KEYBOARD_LL`; do not add a separate hook or Raw Input shortcut dispatch path.
- Capture sequence must start with `VK_LWIN` or `VK_RWIN` while no non-Windows key is already held.
- Additional modifiers (`Ctrl`, `Alt`, `Shift`) may be pressed after Windows key down.
- Recognize arbitrary primary keys (letters, digits, function keys, arrows, numpad, etc.).
- Suppress Windows-key-only presses and all captured sequence key-up events even when eligibility is lost mid-sequence.
- If eligibility is lost or feature is disabled mid-sequence, stop recognizing new shortcuts and drain outstanding suppressed key releases.
- Ignore injected events for capture-start eligibility; they are diagnostic only.
- Shortcut representation includes normalized modifier set and primary key details (`VK`, scan code, extended flag) and readable names (for example `Win+Ctrl+1`, `Win+NumPad1`) for future command mapping.
- Scope restriction for this phase:
  - no command execution,
  - no process launch,
  - no synthetic reinjection,
  - no final mapping/configuration UI.

## Phase 5 — shortcut command mappings (current)
- Add a `Shortcuts` tab immediately after `Settings` with a standard editable mapping grid (`Shortcut`, `Command`) and add/remove row controls.
- Keep Windows key implicit for all mappings; parse an AutoHotkey-compatible subset for modifiers and primary key:
  - modifiers: `^` (Ctrl), `!` (Alt), `+` (Shift), optional side qualifiers `<` and `>`.
  - primary key examples: letters/digits, function keys, arrows/navigation keys, numpad keys.
- Reject unsupported syntax explicitly (for example `#`, `*`, `~`, `$`, `&`, and hotstring/`::` patterns).
- Validate mappings before activation:
  - both `Shortcut` and `Command` are required,
  - parser errors surface in UI,
  - overlapping/conflicting mappings are rejected.
- Runtime matching must reuse existing recognized shortcut events from the current `WH_KEYBOARD_LL` capture pipeline. Do not add a second keyboard hook or a second recognition state machine.
- Maintain a thread-safe immutable snapshot of validated mappings for non-blocking lookup from recognized shortcut diagnostics.
- Execute mapped commands asynchronously outside hook callbacks:
  - queue launch requests and process them on background worker execution,
  - support quoted executable paths and argument tails,
  - use `ProcessStartInfo` with `UseShellExecute=false`,
  - fail closed on parse/start failures and log errors.
- Persist mapping rows with existing user settings infrastructure using original user-entered strings.
- Add diagnostic source `ShortcutCommand` with stages for recognized, matched, queued, attempted, launch succeeded, launch failed, and validation failures.

### Phase 4 automatic hook management extension (current)
- Reuse existing delayed automatic hook reinstall infrastructure for hook-order-sensitive shortcut capture scenarios.
- Auto-reinstall scheduling must occur when hook demand is enabled and full-screen RDP eligibility is true, including:
  - foreground transition to an eligible full-screen RDP window,
  - eligible full-screen transition on same foreground root HWND,
  - foreground eligible root HWND recreation/change,
  - enabling shortcut capture or media suppression demand while already eligible.
- Hook demand is defined as (`Suppress Media Keys` enabled) OR (`Capture Windows Key Shortcuts` enabled).
- Before executing a scheduled reinstall:
  - revalidate current foreground/root identity,
  - revalidate full-screen eligibility,
  - revalidate keyboard hook enabled state.
- Coalesce redundant requests and cancel obsolete pending requests.
- Defer reinstall while shortcut capture is active/draining or suppressed key releases remain outstanding, then reschedule using existing delay.
- Do not add periodic reinstall timers.
- Keep reinstall on existing hook-owning UI/dispatcher thread without changing foreground focus.
- Supplement WinEvent-driven detection with lightweight periodic eligibility evaluation (250ms) reusing the same foreground snapshot/full-screen classifier and transition dedupe state.
- Keep periodic eligibility evaluation enabled by default via persisted `Enable Periodic Eligibility Evaluation` setting.
- Add independent persisted `Log Periodic Eligibility Evaluations` setting (default off) that controls only tick-level periodic evaluation logging.
- Meaningful eligibility transitions and lifecycle policy operations must continue to be logged regardless of periodic tick-logging setting.
- Add native monitoring counters for foreground/location receipt, filtered rejection, native-triggered evaluations/transitions, and periodic evaluations/transitions.
- WinEvent validation mode requirements:
  - Register two independent WinEvent hooks (`EVENT_SYSTEM_FOREGROUND` and `EVENT_OBJECT_LOCATIONCHANGE`) with `eventMin == eventMax` per hook.
  - Use `hmodWinEventProc=IntPtr.Zero`, `idProcess=0`, `idThread=0`, `dwFlags=WINEVENT_OUTOFCONTEXT` for baseline callback-delivery validation.
  - Keep callback delegate and both native hook handles alive for app lifetime while monitoring is enabled.
  - Register/unregister on the WPF dispatcher thread and log registration attempts/results including thread identity and hook handles.
  - Increment raw callback counters before filtering/marshaling and expose callback totals/timestamps in status UI independent of diagnostic logging toggles.
- Native callback processing may schedule a short coalesced delayed eligibility reevaluation to handle full-screen state-settling timing.
- Do not trigger reinstall on polling cadence alone; only meaningful eligibility/lifecycle policy transitions may schedule or cancel pending reinstall requests.
- Add opt-in verbose window-event diagnostics (default off) that logs received foreground/location notifications before app-level filtering with accept/ignore reason metadata.

### Phase 4 diagnostic event log restoration (current)
- The chronological scrolling diagnostic log must remain a first-class UI surface alongside hook/shortcut status panels.
- Preserve bounded retained event history and batched UI updates.
- Display pause/resume must affect UI updates only; event collection and retention continue while paused.
- Filtering (text/source/severity/media/keyboard visibility) must affect display only and must not drop retained entries.
- Provide controls for: clear log, copy selected displayed entries, copy all displayed entries, copy all retained entries, and save retained entries to text file.
- Diagnostic filtering must never affect interception behavior, shortcut recognition, lifecycle scheduling, or media dispatch execution.

## Phase 5 — mappings and configuration
Map device identity plus observed input signature to local action. Support enable/disable, volume step, repeat behavior and optional target media session. Persist versioned JSON under LocalApplicationData/LocalMediaController with safe defaults and atomic replacement. Device handles are transient; use device path and available identifiers, support remapping after reconnect. Provide a learn-input mode with explicit consent. Avoid storing ordinary keyboard events.

## Phase 6 — tray and startup
Add tray icon, open diagnostics/settings, enable/disable, exit, and optional per-user startup (off by default). Keep HWND alive while hidden so background registration remains active. Clean shutdown and single-instance behavior. Document install/run and troubleshooting. Verify behavior after RDP disconnect/reconnect and local audio endpoint changes.

## Acceptance criteria
Phase 1: clean build, passing automated tests, observable registration status and useful keyboard/consumer diagnostics with another local window focused. Phase 2: user-recorded RDP results; no assumption of success. Later phases: local actions without focus change or synthetic input, no unintended duplicate actions, ordinary keyboard unaffected, explicit opt-in for suppression/startup, robust error handling. A remote-side effect is a known limitation unless separately resolved and tested.
