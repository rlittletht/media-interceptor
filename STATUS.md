# Status

Current phase: 1 — implemented; awaiting manual Phase 2 validation.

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
Perform the manual Phase 2 RDP validation locally. Provide sanitized results; do not approve Phase 3 until the results are reviewed.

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
