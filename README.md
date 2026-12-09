# LocalMediaController

LocalMediaController is a Windows utility for controlling local volume, media playback and configurable keyboard shortcuts while a full-screen Remote Desktop (RDP) client owns keyboard focus.

It lets you continue using your existing keyboard and media controls without leaving the remote session or changing the RDP client's Windows-key forwarding settings. The application runs on the **local computer**, not the remote host.

## Engineering Note (from a human!)

The new Windows App (replacing mstsc) is missing a critical feature -- allowing Window key combinations to stay on the local machine rather than capturing them in the full screen RDP session. This makes
it exceptionally frustrating to work in full screen RDP.

**NOTE** this entire app was coded using ChatGPT and GitHub CoPilot. My conversation with ChatGPT generated the prompts (pasted verbatim) for GitHub CoPilot in Visual Studio. 

On the one hand, it iteratively created the application, diagnosing (by directing my manual testing) issues and fixing them. The end result is a feature set I would not have been able to figure out on my own (I can't imaging some of the web searches necessary to chase down all of the esoteric interop hacks its doing).

On the other hand, the code is a mess. Tons of dead end/abandoned code, needlessly complex design decisions, and a very hard to maintain codebase.

I think this makes this, at best, a proof-of-concept prototype. I might start over again (as a human) harvesting everything that the prototype figured out. Then again, it gets the job done and now I can work in a full screen
RDP and use my shortcuts, so...maybe not....

## Features

- **Local audio control:** adjust master volume and mute using the local default audio endpoint.
- **Local media control:** play/pause, next track, previous track and stop through supported local media sessions.
- **Local keyboard shortcuts:** intercept Windows-key-first combinations and launch configurable local commands.
- **Full-screen detection:** distinguish full-screen RDP from ordinary maximized or windowed sessions, avoiding duplicate local actions outside full-screen mode.
- **Automatic keyboard hook management:** monitor foreground and window-state changes and reinstall the hook when required.
- **On-screen display:** show local media action feedback without activating a window or stealing keyboard focus.
- **Persistent configuration:** retain settings and shortcut mappings across application restarts.
- **Diagnostics:** inspect input devices, hook lifecycle, shortcut recognition and dispatch, media sessions and chronological event logs.

## Development status

The project is under active development, currently at Phase 5 (shortcut command mappings) with Phase 4 (hook lifecycle reliability) validation continuing.

Local volume and media control, full-screen interception, Windows-key-first recognition and suppression, native window-event monitoring without periodic evaluation, and shortcut persistence have been manually demonstrated in the development environment. Shortcut command dispatch is implemented; fixes for the latest dispatch integration defects are recorded in `STATUS.md`, but successful end-to-end command execution after those fixes still requires manual confirmation.

The latest documented build and automated tests passed. This does not establish compatibility with every keyboard, media application or RDP client. Tray integration, startup packaging and further lifecycle hardening remain planned work.

## Getting started

### Requirements

- Windows 11.
- .NET 10 SDK.
- Microsoft Windows App (`msrdc.exe`) or classic Remote Desktop Connection (`mstsc.exe`). Both are recognized by the interception policy; manual testing has primarily used Windows App.
- A keyboard or other input device with compatible media controls, if using the media interception feature.

No custom driver or AutoHotkey installation is required. The application is designed to run without administrator privileges.

### Build and run

From a Developer or regular PowerShell prompt, change to the repository root (for example, `D:\dev\active\media-interceptor`):

```powershell
dotnet restore LocalMediaController.slnx
dotnet build LocalMediaController.slnx -c Debug --no-restore
dotnet test tests\LocalMediaController.Tests\LocalMediaController.Tests.csproj -c Debug --no-build
dotnet run --project src\LocalMediaController\LocalMediaController.csproj -c Debug --no-build
```

### Visual Studio

Open `LocalMediaController.slnx`. Right-click the `LocalMediaController` WPF project under `src` and select **Set as Startup Project**. The startup target should be `LocalMediaController`, not `LocalMediaController.Core` or `LocalMediaController.Tests`.

Press **F5** to run with the debugger or **Ctrl+F5** to run without it. Breakpoints in the WPF and Core projects are supported.

## Initial configuration

In the **Settings** tab, use the following configuration for the intended full-screen RDP scenario:

| Setting | Recommended value | Purpose |
|---|---|---|
| Enable RawInput | On for media control | Receive physical media input in the background. |
| Enable KeyboardHook | On | Intercept eligible keyboard events. |
| RDP Foreground Only | On | Restrict media interception to RDP. |
| Require Full-Screen RDP Window | On | Avoid intercepting ordinary maximized/windowed RDP. |
| Enable Automatic Hook Management | On | Manage hook precedence as eligibility changes. |
| Suppress Media Keys | On for media control | Prevent eligible media events from reaching the remote session. |
| Enable Local Media Actions | On for media control | Execute local volume and playback actions. |
| Capture Windows Key Shortcuts | On for shortcuts | Capture Windows-key-first sequences independently of media actions. |
| Enable Periodic Eligibility Evaluation | Off | Optional diagnostic fallback; native events are the normal path. |
| Log Periodic Eligibility Evaluations | Off | Control periodic tick logging independently of evaluation. |

These are recommended operating settings, not a claim that every option is enabled by default. Keep ordinary keyboard diagnostics, capture-all-keys diagnostics and verbose window-event diagnostics disabled unless troubleshooting.

Enter full-screen RDP and test local volume or a configured shortcut. Exit full-screen and verify that automatic interception stops under the recommended policy.

## Keyboard shortcuts

Use the **Shortcuts** tab to add, edit or remove mappings. Each mapping has two fields: `Shortcut` and `Command`. Valid committed edits are published to the runtime configuration and persisted in user settings. Invalid edits retain the last valid runtime configuration.

### Shortcut syntax

The Windows key is implicit. Enter only the remaining modifiers and primary key using the supported subset of AutoHotkey hotkey notation.

| Syntax | Meaning |
|---|---|
| `^` | Control |
| `!` | Alt |
| `+` | Shift |
| `<` | Left-side qualifier for the following modifier |
| `>` | Right-side qualifier for the following modifier |

Examples:

| Shortcut | Physical combination |
|---|---|
| `e` | Win+E |
| `^1` | Win+Ctrl+1 |
| `!1` | Win+Alt+1 |
| `+1` | Win+Shift+1 |
| `^!1` | Win+Ctrl+Alt+1 |
| `>^1` | Win+Right Ctrl+1 |
| `<^1` | Win+Left Ctrl+1 |
| `>^+>!1` | Win+Right Ctrl+Shift+Right Alt+1 |
| `^Numpad1` | Win+Ctrl+Numpad1 |
| `F12` | Win+F12 |
| `^Left` | Win+Ctrl+Left Arrow |

Letters, digits, function keys, navigation keys and numpad keys are supported by the mapping design. Definitions are case-insensitive; modifier order in a definition does not affect matching. Top-row digits and numpad digits are distinct. Modifier matching is exact, with optional left/right qualifiers. Conflicting or overlapping mappings are rejected.

This is not an AutoHotkey scripting engine. Do not include `#` (Windows key), wildcard or pass-through prefixes, custom combinations, hotstrings or script statements.

### Commands

The command field accepts a local command line with an executable path and optional arguments. Quote executable paths containing spaces. Example mappings (not installed defaults):

| Shortcut | Command |
|---|---|
| `e` | `explorer.exe` |
| `^1` | `C:\Scripts\SwitchToDesktop1.bat` |
| `^2` | `C:\Scripts\SwitchToDesktop2.bat` |
| `+n` | `notepad.exe` |
| `^F12` | `"C:\Program Files\MyApp\MyApp.exe" --desktop 1` |

Batch files are part of the intended command support; verify script launching and quoting in your environment. Only configure commands you trust. Commands run locally with the application's user privileges, asynchronously outside the keyboard hook. Successful process launch does not establish successful command completion.

### Capture behavior

- Press the Windows key **first**, with no non-Windows key already held. Then press any additional modifiers and the primary key.
- For example, Win followed by Ctrl and 1 qualifies; Ctrl followed by Win and 1 does not.
- In eligible full-screen RDP, captured sequences are suppressed. Mapped sequences request local execution; unmapped sequences and Windows-key-only presses are suppressed without executing a command.
- Holding a primary key does not repeatedly launch the command. Separate primary key presses while Windows remains held can trigger separate commands.
- When eligibility is lost or capture is disabled mid-sequence, outstanding suppressed releases are drained to avoid inconsistent key state.
- Outside eligible full-screen RDP, shortcut capture does not introduce additional suppression or execute mapped commands.

## User interface

| Tab | Purpose |
|---|---|
| Home | Raw Input registration status; default startup tab. |
| Settings | Input capture, suppression, hook timing, local media, overlay and diagnostic options. |
| Shortcuts | Editable shortcut/command mappings, validation and persistence. |
| Commands | Manual hook reinstall, local volume/playback tests and device commands. |
| Media sessions and commands | GSMTC session inspection, application window discovery and experimental media command tools. |
| Diagnostics | Hook and shortcut status, eligibility counters, device enumeration and retained chronological log. |

Background capture, dispatch and diagnostic collection are intended to continue regardless of the selected tab.

## Media playback and overlay

Volume and mute use NAudio/Core Audio against the default local multimedia render endpoint. The default volume step is 2%, configurable in Settings.

Playback commands use Windows Global System Media Transport Controls (GSMTC) and the current media session. Available actions depend on the selected application's capabilities. Use **Media sessions and commands** to inspect registered sessions, playback status and metadata.

Applications that do not expose a GSMTC session require separate handling. Pandora has been investigated using targeted `WM_HOTKEY` posting; manual targeting and posting tools are available. The supporting documents do not consistently establish the status of automatic Pandora fallback integration, so do not assume every non-GSMTC player is supported.

The reusable, non-activating overlay provides feedback for executed automatic media actions. Volume feedback reflects actual endpoint readback. The overlay is monitor-aware, click-through and supports optional animations. Manual media test buttons do not normally trigger it.

## Architecture

```text
LocalMediaController.slnx
src/
  LocalMediaController/       WPF host, Windows interop, services and UI
  LocalMediaController.Core/  Testable policy, parsing and state logic
tests/
  LocalMediaController.Tests/ xUnit tests
```

The WPF host targets `net10.0-windows10.0.19041.0`; platform-independent logic uses .NET 10 where practical.

- **Raw Input:** registers keyboard and consumer-control collections with `RIDEV_INPUTSINK` and `RIDEV_DEVNOTIFY`. It is the sole hardware source for automatic local media actions; receiving Raw Input does not itself suppress remote delivery.
- **Low-level keyboard hook:** `WH_KEYBOARD_LL` suppresses eligible media events and recognizes Windows-key-first shortcuts. It is the authoritative shortcut capture path, not a second media action source.
- **Eligibility and lifecycle:** shared full-screen policy uses foreground/root window identity, DWM frame bounds and monitor bounds. Native foreground/location WinEvents and coalesced delayed reevaluation drive hook management. Reinstall requests are canceled or deferred when appropriate.
- **Dispatch:** media actions and shortcut commands execute outside native input callbacks. Shortcut matching uses a thread-safe validated mapping snapshot; command launching uses a background queue and injectable launcher.
- **DirectHid:** optional HidSharp-based diagnostic capture, not an automatic action source.

Normal automatic interception does not depend on synthetic keyboard input. Experimental synthetic input and application-message tools are separate diagnostic facilities.

## Troubleshooting

| Symptom | What to check |
|---|---|
| Media keys or shortcuts reach RDP | Verify full-screen eligibility, relevant capture/suppression options and automatic hook management. Try the manual **Reinstall Keyboard Hook** command with its configurable delay while returning focus to RDP. |
| Duplicate local media actions | Ensure **Require Full-Screen RDP Window** is enabled and verify that ordinary maximized windows are not classified as full-screen. |
| No media playback response | Inspect registered GSMTC sessions and supported commands; test local media commands manually. |
| Shortcut recognized but command not launched | Verify the committed mapping and active runtime mapping count. Inspect `ShortcutCommand` recognition, matching, queue and process launch diagnostics. Start with `e` mapped to `notepad.exe`. |
| Full-screen transition not detected | Inspect WinEvent registration, callback and transition counters and `HookLifecycle` logs. Temporarily enable periodic eligibility evaluation to isolate native notification issues. |
| HID report not decoded | Inspect raw report hex and device diagnostics. A scoped fallback exists for the tested `VID_3434/PID_0161` report format; other devices may require further decoder work. |

The Diagnostics tab retains bounded chronological history with text/source/severity filtering, pause/resume, auto-scroll, copy and save controls. Display filters should not affect capture or dispatch. Enable ordinary keyboard logging only for short, non-sensitive tests; sanitize diagnostic exports before sharing.

## Known limitations and remaining work

- Hook ordering is not guaranteed across all RDP client versions and timing conditions. Manual reinstall remains a recovery option.
- Native transition monitoring has worked without polling in the tested environment; broader reconnect, multi-monitor and transition reliability validation remains appropriate.
- Generic HID decoding is not complete for every device/report format.
- Media playback depends on application capabilities; message delivery alone is not proof of playback execution.
- End-to-end shortcut command dispatch following the latest fixes, including batch file quoting and launch behavior, still needs manual validation.
- Tray integration, optional per-user startup, packaging and further lifecycle hardening are planned, not current features.

## Project documentation

- [SPECIFICATION.md](SPECIFICATION.md) — requirements, architecture and acceptance criteria.
- [STATUS.md](STATUS.md) — current implementation, known defects, automated results and manual validation gates.
- [DECISIONS.md](DECISIONS.md) — architectural and implementation decisions and rationale.
- [HISTORY.md](HISTORY.md) — historical implementation journal.

Keep these documents current as development progresses. Record manual validation separately from automated test results, and do not mark experimental behavior verified without evidence.
