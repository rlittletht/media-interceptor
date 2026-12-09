# Status

Current phase: **Phase 4 diagnostics hardening + automatic hook lifecycle reliability investigation**.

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
	- optional periodic eligibility fallback evaluation (250ms, default off) reusing existing snapshot/classifier,
  - eligibility transition dedupe state,
  - policy evaluation on transition updates for both scheduling and pending-cancel outcomes.
- Restored chronological diagnostic event log with retained history, batched display updates, filtering, copy/save controls, pause/resume display, and auto-scroll toggle.
- Opt-in verbose window-event diagnostics (default off) including pre-filter notification metadata and ignore reasons.
- Extended hook diagnostics status with transition timing/source and notification/evaluation counters.
- Diagnostic toggle `Enable Periodic Eligibility Evaluation` now persists and starts/stops timer immediately when changed.

## User-confirmed manual findings
- Local media and volume control functionality was working before Windows shortcut capture development began.
- Automatic media interception is required for full-screen RDP, not ordinary maximized RDP windows.
- Windows-key-first shortcut capture works after manually reinstalling the keyboard hook while RDP is full-screen.
- Automatic hook management does not yet reliably eliminate the need for manual reinstallation.
- The chronological scrolling diagnostic log needed restoration.
- New finding: switching Windows App into/out of full-screen produced no `KeyboardHookLifecycle` entries prior to transition-monitoring hardening.

## Root-cause findings (current investigation)
- Likely transition-detection gap rather than native hook replacement defect:
  - location-change filtering required event root HWND to equal foreground root HWND,
  - no periodic fallback existed when WinEvent notifications were missing/filtered/too-early,
  - lifecycle transitions could therefore be missed and no reinstall request generated.
- Manual reinstall path still uses same native hook replacement (`Disable` -> `Enable`) and continues to recover shortcut capture.

## Implemented but awaiting manual validation
- Verbose window-event diagnostics toggle and pre-filter callback logging with accepted/ignored reasons.
- Optional periodic eligibility fallback (250ms) integrated with existing transition/lifecycle path; event-driven monitoring remains active when disabled.
- Eligibility transition diagnostics now include previous/current process/HWND/full-screen/eligibility and transition source.
- Status panel fields for:
  - current foreground HWND/process,
  - current full-screen classification,
  - current interception eligibility,
  - last evaluation and transition times,
  - last transition source,
  - foreground/location notification counts,
  - periodic evaluation count,
  - eligibility transition count.
- Lifecycle policy evaluation now runs on transition updates whenever automatic management is enabled, so pending reinstalls can be canceled on ineligible/non-RDP exits.

## Known defects
- Shortcut capture reliability after automatic transitions is still pending manual confirmation in real Windows App full-screen scenarios.

## Open technical questions
- Does Windows App emit location-change notifications on non-foreground child/auxiliary HWNDs during full-screen transitions on this environment?
- Are observed failures predominantly notification-loss, notification-ordering, or delayed-window-state-settling timing issues?

## Latest automated results
- `dotnet build LocalMediaController.slnx -c Debug` — **passed**.
- `run_tests` (`Project=LocalMediaController.Tests`) — **passed** (172 total, 172 passed, 0 failed).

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
5. Update DECISIONS/HISTORY with validated environment-specific event behavior.

## Remaining development phases
- **Phase 5**: shortcut/media mappings and configuration persistence (not started).
- **Phase 6**: tray/startup packaging and lifecycle hardening (not started).

## Historical record
- Full chronological implementation journal has been preserved in `HISTORY.md`.
