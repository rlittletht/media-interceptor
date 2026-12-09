# Status

Current phase: **Phase 5 shortcut command mappings + Phase 4 lifecycle reliability validation**.

## Current implemented functionality
- WPF/.NET 10 local diagnostic application with Raw Input registration and bounded diagnostics.
- Optional `WH_KEYBOARD_LL` diagnostics and suppression path for tracked media keys.
- Full-screen RDP interception eligibility policy shared across:
  - media suppression,
  - Raw Input automatic local action dispatch,
  - automatic hook lifecycle scheduling.
- Local media action dispatch (Core Audio + GSMTC) gated by policy and opt-in controls.
- Overlay feedback for executed local actions.
- Experimental diagnostics:
  - DirectHid capture,
  - application window discovery,
  - Pandora WM_HOTKEY targeting/posting,
  - experimental app command tools.
- Experimental Windows-key-first shortcut capture in existing keyboard hook path (opt-in, no command mapping/execution).
- Automatic hook lifecycle management with delayed schedule/cancel/coalesce/deferral logic.
- Transition monitoring hardening:
  - foreground + location WinEvent monitoring,
	- periodic eligibility fallback evaluation (250ms, default on) reusing existing snapshot/classifier,
  - eligibility transition dedupe state,
  - policy evaluation on transition updates for both scheduling and pending-cancel outcomes.
- Restored chronological diagnostic event log with retained history, batched display updates, filtering, copy/save controls, pause/resume display, and auto-scroll toggle.
- Opt-in verbose window-event diagnostics (default off) including pre-filter notification metadata and ignore reasons.
- Extended hook diagnostics status with transition timing/source and notification/evaluation counters.
- Diagnostic toggles now split into behavior vs verbosity:
	- `Enable Periodic Eligibility Evaluation` (default off) controls fallback timer behavior.
  - `Log Periodic Eligibility Evaluations` (default off) controls only per-tick periodic diagnostic logging.
- Main window UI reorganized into five tabs without behavior changes:
  - Home,
  - Settings,
  - Commands,
  - Media sessions and commands,
  - Diagnostics.
- Configurable shortcut command mappings:
  - new `Shortcuts` tab (immediately after `Settings`) with editable `Shortcut`/`Command` grid,
  - row add/remove controls and validation feedback,
  - AutoHotkey-subset parser (`^`, `!`, `+`, optional `<`/`>` side qualifiers; Windows key implicit),
  - overlap/conflict validation before activation,
  - immutable validated mapping snapshot used by existing recognized shortcut events,
  - asynchronous background command dispatch via injectable launcher,
  - persisted mapping rows in user settings.
- New `ShortcutCommand` diagnostics for recognition/matching/queue/launch outcomes.

## User-confirmed manual findings
- Local media and volume control functionality was working before Windows shortcut capture development began.
- Automatic media interception is required for full-screen RDP, not ordinary maximized RDP windows.
- Windows-key-first shortcut capture works after manually reinstalling the keyboard hook while RDP is full-screen.
- Automatic hook management does not yet reliably eliminate the need for manual reinstallation.
- The chronological scrolling diagnostic log needed restoration.
- New finding: switching Windows App into/out of full-screen produced no `KeyboardHookLifecycle` entries prior to transition-monitoring hardening.

## Root-cause findings (current investigation)
- Updated finding from latest manual validation: native callback delivery diagnostics showed zero increments for all native counters, indicating a baseline registration/delivery observability defect before full-screen transition analysis.
- Identified implementation defects in prior registration path:
  - single combined-range hook registration with `WINEVENT_SKIPOWNPROCESS` prevented strict baseline validation,
  - hook registration was not explicitly started at app startup when automatic management checkbox defaulted enabled,
  - diagnostics did not expose per-hook registration state/handles and raw callback totals early enough for baseline triage.
- Manual reinstall path still uses same native hook replacement (`Disable` -> `Enable`) and continues to recover shortcut capture.
- Shortcut mapping persistence + execution defects shared a configuration propagation root cause:
  - shortcut mappings were not persisted on app close because shortcut mapping save was not called in `Window_Closing`,
  - recognized shortcut dispatch rejected modifier parsing when `ModifierState` included `LWin`/`RWin`, so matching was skipped before runtime lookup.
- DataGrid edit commit timing required commit-safe deferred publication:
  - edit-ending events can occur before values are fully committed,
  - commit scheduling now defers validation/publication to background dispatcher after commit,
  - invalid edits preserve the last valid runtime snapshot rather than clearing active mappings.
- Additional dispatch root cause confirmed for current manual failure:
  - recognized non-media shortcuts were only published to `HookDiagnosticEvent` when `CaptureAllKeys` was enabled,
  - normal shortcut capture mode (`CaptureAllKeys` off) still updated shortcut capture snapshot/status and suppression state,
  - but `MainWindow.AddKeyboardHookDiagnostic` (which invokes `TryDispatchShortcutCommand`) never received recognized shortcut events.
  - Fix: publish `HookDiagnosticEvent` for recognized shortcuts regardless of `CaptureAllKeys`, preserving suppression behavior and callback return ordering.

## Implemented but awaiting manual validation
- Verbose window-event diagnostics toggle and pre-filter callback logging with accepted/ignored reasons.
- WinEvent registration now uses two independent hooks:
  - `EVENT_SYSTEM_FOREGROUND -> EVENT_SYSTEM_FOREGROUND`
  - `EVENT_OBJECT_LOCATIONCHANGE -> EVENT_OBJECT_LOCATIONCHANGE`
  - `dwFlags=WINEVENT_OUTOFCONTEXT` baseline validation (no `WINEVENT_SKIPOWNPROCESS`).
- Registration diagnostics now log attempt/result metadata including event min/max, flags, filters, native/managed thread IDs, dispatcher-thread confirmation, hook handles, and Win32 errors.
- Startup now explicitly activates WinEvent registration when automatic management is enabled; shutdown unhooks both handles via dispatcher-thread lifecycle path.
- Raw callback-entry instrumentation now increments total callback count and updates last-callback timestamp before filtering/evaluation.
- Added `WinEvent Monitor Only (diagnostic)` mode to isolate native callback delivery from eligibility/lifecycle integration.
- Periodic eligibility fallback (250ms) retains independent periodic tick-logging toggle.
- UI organization update moved existing controls into dedicated tabs and groups while preserving x:Name, event handlers, and existing behavior.
- Eligibility transition diagnostics now include previous/current process/HWND/full-screen/eligibility and transition source.
- Status panel fields for:
  - current foreground HWND/process,
  - current full-screen classification,
  - current interception eligibility,
  - last evaluation and transition times,
  - last transition source,
	- foreground/location notification counts,
	- total WinEvent callback count and last callback timestamp,
	- WinEvent registration status and per-hook handles,
  - rejected native notification count,
  - native-triggered evaluation count,
  - native-triggered transition count,
  - periodic evaluation count,
  - periodic-triggered transition count,
  - total eligibility transition count.
- Coalesced delayed native reevaluation (120ms) after accepted foreground/location notifications to handle state-settling timing.
- Lifecycle policy evaluation now runs on transition updates whenever automatic management is enabled, so pending reinstalls can be canceled on ineligible/non-RDP exits.

## Known defects
- Shortcut capture reliability after automatic transitions is still pending manual confirmation in real Windows App full-screen scenarios.

## Open technical questions
- Does Windows App emit location-change notifications on non-foreground child/auxiliary HWNDs during full-screen transitions on this environment?
- Are remaining misses predominantly notification-loss, notification-ordering, or still-uncovered state-settling timing edge cases?

## Latest automated results
- `dotnet build LocalMediaController.slnx -c Debug` — **passed**.
- `run_tests` (`Project=LocalMediaController.Tests`) — **passed** (updated after dispatch integration fixes).

Automated success does **not** imply manual RDP behavior is fully validated.

## Immediate next steps (manual validation gate)
1. Enable automatic hook management and reproduce full-screen enter/exit with Windows App.
2. Verify chronological log includes:
   - received/ignored/accepted window events,
   - transition source (foreground/location/periodic/config),
   - eligibility transition details,
   - policy decisions,
   - automatic reinstall schedule/cancel/defer/start/complete.
3. If native notifications are absent or filtered, confirm periodic evaluation detects transition and drives same lifecycle path.
4. Compare successful manual reinstall run versus automatic run using request/generation/correlation fields.
5. Add shortcut mappings in `Shortcuts` tab and verify recognized shortcuts queue and launch intended local commands.
6. Confirm persistence round-trip in real app session by checking diagnostics `ShortcutCommand` load/save path and mapping counts.
7. Confirm validation behavior for unsupported syntax/conflicts and verify invalid edits preserve last valid runtime snapshot.
8. Validate new correlation-id shortcut execution trace (`ShortcutRecognized` -> `RecognitionPublished` -> `MappingLookup*` -> `CommandQueued` -> `CommandDequeued` -> `ProcessLaunch*`).
9. Validate `Test selected shortcut` button executes via production shortcut dispatcher path.
10. Update DECISIONS/HISTORY with validated environment-specific event behavior.

## Remaining development phases
- **Phase 6**: tray/startup packaging and lifecycle hardening (not started).

## Historical record
- Full chronological implementation journal has been preserved in `HISTORY.md`.
