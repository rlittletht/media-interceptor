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

Add dated entries for implementation choices, alternatives and evidence. Do not mark hypotheses verified without test results.
