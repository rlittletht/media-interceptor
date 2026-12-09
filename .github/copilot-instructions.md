# Copilot Instructions

## General Guidelines
- Read README.md, SPECIFICATION.md, STATUS.md and DECISIONS.md before implementation. Implement only the explicitly requested phase. Do not advance past manual test gates without approval.
- Never generate synthetic keystrokes, capture typed text, persist raw keyboard logs automatically, require elevation, or install drivers. Do not enable input suppression or startup by default. Verify API signatures against official documentation or installed SDK rather than guessing. Build and run tests; report exact commands/results and distinguish manual tests from automated tests. Do not claim RDP validation unless the user performed it. Update STATUS.md and DECISIONS.md with changes, assumptions, blockers and next steps. Ask before major deviations. Keep unrelated files unchanged.

## Code Style
- Use C#/.NET 10, WPF, nullable reference types, PascalCase public identifiers and conventional .NET naming. Prefer straightforward, maintainable code; isolate Win32 P/Invoke and media APIs behind focused classes. Use pointer-safe interop and check native return values. Keep UI responsive and layouts constrained to window width with vertical scrolling only. Prefer dependency injection only where useful for testing; avoid unnecessary frameworks. Use comments for non-obvious native contracts and lifecycle decisions.

## Project-Specific Rules
- Implement configurable local shortcut commands using Windows-key-first capture with an AutoHotkey-style syntax subset.
- Preserve existing suppression/capture behavior.
- Use thread-safe runtime snapshots.
- Persist mappings via app settings.
- Add comprehensive parser/matcher/launcher tests with an injectable process launcher.
