# Decisions

| Decision | Rationale | Status |
|---|---|---|
| Raw Input first | Reuse existing hardware; test background delivery before investing | Proposed |
| WPF / .NET 10 | Fits Windows interop and existing development workflow | Proposed |
| Direct audio/media APIs | Avoid keyboard routing through RDP | Proposed |
| Diagnostics before actions | Establish actual device reports and duplicate behavior | Proposed |
| Suppression separate and opt-in | Raw Input is observational; hooks have limitations | Proposed |
| USB serial fallback | Avoid keyboard capture if Raw Input proves unsuitable | Deferred |

## 2026-12-07

| Decision | Rationale | Status |
|---|---|---|
| Separate core input mapping and WPF diagnostic host | Keeps report bounds and usage/VK mapping testable without a native window | Implemented in Phase 1 |
| Use `RIDEV_INPUTSINK` plus `RIDEV_DEVNOTIFY` | Required for background delivery hypothesis and device-change diagnostics | Implemented; efficacy unvalidated |
| Keep HID parsing defensive and report raw hex | Preparsed HID decoding varies by descriptors; unsupported reports must not crash diagnostics | Implemented |
| Media-only display and opt-in keyboard diagnostics | Avoid routine capture of typed text and minimize sensitive log content | Implemented |
| Defer media actions, suppression and startup | They require the manual Phase 2 feasibility gate | Deferred |
| Register each Raw Input device class separately with per-call diagnostics | Isolates `RegisterRawInputDevices` failures by usage page/usage and captures exact parameters for Win32 error triage | Implemented |
| Enforce nonzero HWND and runtime `RAWINPUTDEVICE` size check before registration | Prevents invalid registration timing/parameters and verifies expected 16-byte struct size on x64 | Implemented |
| Correct `RIDEV_DEVNOTIFY` constant to `0x00002000` | Previous value overlapped `RIDEV_REMOVE`, producing invalid registration flags and Win32 error 87 | Implemented |
| Allocate `RIDI_DEVICE_NAME` buffers as UTF-16 bytes (`chars * 2`) | Win32 returns name length as characters; byte-underallocation can corrupt heap | Implemented |
| Add optional `WH_KEYBOARD_LL` diagnostics in Phase 2 | Provides independent evidence path when Raw Input media delivery is absent under Windows App/RDP focus conditions | Implemented as diagnostic-only, no suppression |
| Add optional DirectHid diagnostics via HidSharp | Enables device-level report observation and open/access failure evidence independent of Raw Input message routing | Implemented as experimental path |
| Tag every event with capture source and foreground app context | Correlates behavior differences across RawInput/KeyboardHook/DirectHid under focus/RDP states | Implemented |
| Add optional KeyboardHook "capture all keys" diagnostic mode | Distinguishes hook installation/callback delivery issues from media-VK filtering gaps on specific hardware paths | Implemented for troubleshooting |
| Accept Raw Input background capture as verified for msrdc maximized focus (tested device path) | Captured `RIM_INPUTSINK` HID reports were observed for `VID_3434/PID_0161`; prior failure was visibility/filtering, not delivery loss | Verified for tested hardware; broader validation pending |
| Treat HID parser results as HIDP NTSTATUS and log parse statuses/capabilities | Avoids false decode failures from incorrect success checks and improves diagnosability across devices | Implemented |
| Add tightly scoped fallback decoder for `VID_3434/PID_0161` (`0x04 + LE usage16`) | Preserves diagnostics when generic parser cannot decode this known report format without affecting other devices | Implemented with strict VID/PID and report format guard |
| Use Raw Input as the sole hardware command source for Phase 3 dispatch | Preserves deterministic flow and prevents duplicate command paths from hook/direct HID diagnostics | Implemented |
| Gate Raw Input dispatch on suppression-enabled + RDP-foreground + explicit local-action enable | Reduces unintended local actions outside intended RDP scenario while keeping manual testing possible | Implemented for initial policy |
| Keep keyboard hook/direct HID out of action dispatch | Hook is suppression/diagnostic only; DirectHid remains diagnostic only per phase scope | Implemented |
| Keep hook precedence as a known limitation | Successful suppression was observed after delayed reinstall, but precedence is not guaranteed in all timing states | Documented limitation |
| Add automatic hook lifecycle management via foreground WinEvent monitoring | Reduces manual reinstall timing dependency by scheduling delayed reinstall only for RDP foreground transitions, with cancellation/coalescing guards | Implemented in Phase 4 |
| Keep automatic lifecycle opt-in and default off | Preserves explicit user control and avoids changing baseline behavior without operator intent | Implemented in Phase 4 |
| Evaluate lifecycle transitions through Core policy state | Makes schedule/cancel/coalesce behavior deterministic and unit-testable independent of WPF threading and Win32 callback timing | Implemented in Phase 4 |
| Re-check foreground at timer execution before reinstall | Prevents stale reinstall actions when focus changes before delayed execution | Implemented in Phase 4 |
| Show local media outcome via dedicated non-activating OSD window | Local actions execute via Core Audio/GSMTC and may not trigger Windows native media indicator; explicit local feedback is required | Implemented |
| Trigger OSD only for successful executed RawInput dispatch outcomes | Prevents misleading feedback for suppressed/release/rejected/duplicate inputs and preserves policy semantics | Implemented |
| Position OSD by foreground window handle captured at request time | Keeps monitor selection aligned to action context in multi-monitor RDP scenarios | Implemented |
| Keep OSD visuals and icon geometries in a separate resource dictionary | Reusable styling and icon assets without coupling visual definitions to presenter logic | Implemented |
| Keep Pandora WM_HOTKEY support as diagnostics-only until manual validation | Prevents unverified targeting/delivery assumptions from entering automatic dispatch path; requires explicit Spy++ correlation first | Implemented for experimental workflow |

## 2026-12-08

| Decision | Rationale | Status |
|---|---|---|
| Require full-screen RDP (default on) for automatic suppression + Raw Input dispatch under RDP-only policy | Foreground RDP-only gating produced duplicate local actions when Windows App was foreground but not full-screen; full-screen state is the practical eligibility boundary | Implemented |
| Centralize interception eligibility in shared policy + snapshot model | Hook suppression, Raw Input dispatch, and hook lifecycle must not drift into inconsistent decisions across transitions | Implemented |
| Use root-window + DWM extended-frame classification with monitor/virtual bounds and tolerance | Distinguishes true full-screen from normal/maximized windows, supports DPI/border offsets and multi-monitor spanning cases | Implemented with documented assumptions |
| Keep IsZoomed/maximized as diagnostic signal only, with auto-hide taskbar guard | Maximized state is not reliable proof of full-screen and can misclassify when work area equals monitor bounds | Implemented |
| Refresh eligibility on both foreground and location-change window events | RDP windows can enter/exit full-screen without focus loss or HWND change; eligibility must track transitions promptly | Implemented |
| Persist `Require Full-Screen RDP Window` as user setting | Allows default-safe behavior while preserving prior foreground-only behavior for diagnostics when explicitly disabled | Implemented |

## 2026-12-09

| Decision | Rationale | Status |
|---|---|---|
| Implement Windows-key shortcut capture as experimental and opt-in (`Capture Windows Key Shortcuts`, default off) | Preserves current validated media-control behavior while enabling controlled diagnostics for ordinary shortcut interception in full-screen RDP | Implemented |
| Reuse existing full-screen RDP eligibility snapshot for shortcut capture start | Keeps eligibility criteria centralized and consistent across interception features | Implemented |
| Keep shortcut recognition in existing `WH_KEYBOARD_LL` path (no second hook, no Raw Input shortcut dispatch) | Avoids duplicated pipelines and state drift; minimizes additional hook/lifecycle complexity | Implemented |
| Require Windows-key-first sequence start with no non-Windows key already held | Enforces explicit local capture intent and prevents accidental interception of ordinary modifier-first combinations | Implemented |
| Maintain explicit suppression-release drain state when eligibility/option changes mid-sequence | Prevents stuck modifier/key states and ensures key-up suppression consistency for keys whose key-down was suppressed | Implemented |
| Separate shortcut capture from command execution in this phase | Limits risk and keeps scope focused on capture/suppression/diagnostics evidence before adding executable mappings | Implemented |
| Define auto hook-management demand as media suppression OR shortcut-capture enabled | Hook ordering issues affect both interception paths; reinstall should only run when at least one path currently needs the keyboard hook | Implemented |
| Schedule reinstall on demand-enable transition even when eligible foreground key is unchanged | Option toggles can occur without foreground/HWND transitions; unchanged-key coalescing alone would miss required reinstall | Implemented |
| Defer scheduled reinstall while shortcut capture is active/draining or suppressed key releases remain outstanding | Reinstall during active suppression could break release-drain guarantees and create inconsistent key-up handling | Implemented |
| Include trigger reason, demand flags, delay, request id, and generation in lifecycle diagnostics | Manual validation requires deterministic evidence of why reinstall was scheduled/canceled/deferred/completed | Implemented |
| Keep chronological diagnostic history independent from active display filters | Filters previously dropped events at enqueue time, reducing evidence quality for hook-ordering investigation | Implemented |
| Distinguish manual vs automatic reinstall diagnostics while using same native replacement path | Investigation requires clear causality and path comparison; both paths call `KeyboardHookDiagnostics.Reinstall()` (`Disable` -> `Enable`) | Implemented |
| Add first-callback-after-install diagnostic marker by hook generation | Confirms when callbacks resume after reinstall and supports hook-order timing analysis | Implemented |
| Add opt-in verbose WinEvent diagnostics before event filtering (default off) | Full-screen transition issues may come from notification source/ID/HWND mismatch; pre-filter visibility is needed without permanent log noise | Implemented |
| Add periodic (250ms) eligibility evaluation fallback reusing existing snapshot/classifier | Native notifications can be missed, filtered, or arrive before state settles; periodic evaluation closes transition-detection gaps without periodic reinstalling | Implemented |
| Evaluate lifecycle policy on all eligibility transitions when automatic management is enabled | Pending reinstall requests must be canceled on non-RDP/ineligible exits even when transition source is not foreground-root change | Implemented |
| Keep periodic eligibility evaluation enabled by default with independent periodic tick-logging toggle | Manual validation showed periodic evaluation is currently required for full-screen transition reliability; logging verbosity must not change behavior | Implemented |
| Add source-specific native/periodic eligibility counters in status UI | Reliability investigation requires behavior-level telemetry independent of verbose log filters/toggles | Implemented |
| Add coalesced delayed native reevaluation after accepted foreground/location notifications | Native notifications can precede final full-screen state; delayed recheck reduces transition timing misses without unconditional reinstall | Implemented |
| Split WinEvent registration into two independent hooks with explicit baseline validation flags | Manual validation showing zero callback counters indicates registration/delivery must be isolated from integration concerns first | Implemented |
| Remove `WINEVENT_SKIPOWNPROCESS` during callback-delivery validation | Baseline diagnostics must prove callback entry delivery independent of process-skip filtering | Implemented |
| Add optional WinEvent monitor-only diagnostic mode | Isolates native callback delivery from eligibility filtering and lifecycle side-effects while keeping dispatcher-thread registration path identical | Implemented |
| Reuse existing recognized shortcut events to drive command mapping lookup and dispatch | Preserves a single authoritative shortcut capture/suppression pipeline and avoids introducing hook/state-machine drift | Implemented |
| Keep mapping runtime data as immutable validated snapshot | Enables lock-bounded updates with thread-safe read lookup from hook diagnostic flow | Implemented |
| Execute mapped commands through background queue + injectable launcher | Prevents blocking hook callbacks and enables deterministic unit testing for launch success/failure paths | Implemented |
| Persist shortcut mapping rows as serialized original strings in user settings | Preserves user-entered format while allowing startup revalidation and non-destructive recovery from invalid rows | Implemented |
| Add dedicated `ShortcutCommand` diagnostics source and filter option | Separates command-mapping evidence from low-level hook capture diagnostics for easier investigation | Implemented |
| Trigger shortcut configuration validation/publication only after DataGrid commit completion (deferred, deduped) | `CellEditEnding`/`RowEditEnding` can precede final bound value commit; deferred single-shot scheduling avoids stale reads and reentrancy loops | Implemented |
| Preserve last valid runtime shortcut snapshot when current grid edit is invalid | Prevents accidental runtime command disablement from temporary/incomplete edits while still surfacing validation errors in UI | Implemented |
| Treat `LWin`/`RWin` as ignorable in runtime modifier-state parsing for command matching | Windows modifier is implicit in mapping syntax; recognized shortcut modifier state includes Win tokens that must not block parsing/matching | Implemented |
| Persist shortcut mappings on window close after committing pending grid edits | Ensures save/load round-trip captures final user-edited values even when edit session is still active at close time | Implemented |

Add dated entries for implementation choices, alternatives and evidence. Do not mark hypotheses verified without test results.
