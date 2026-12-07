# Copilot Agent prompts

Paste one prompt at a time. Do not run all phases in one request.

## Phase 1 — bootstrap and diagnostics
Read README.md, SPECIFICATION.md, .github/copilot-instructions.md, STATUS.md and DECISIONS.md. Create the solution and projects and implement Phase 1 only. Build, run automated tests, fix compilation errors and provide exact local launch and manual RDP testing instructions. Update status and decisions. Do not implement media actions, suppression or startup. Stop for my manual validation.

## Phase 2 — analyze manual results
Read the manual results I provide and compare them with the Phase 2 gate. Explain which input path is usable, duplicates, remote effects and any remaining uncertainties. Improve diagnostics only if needed. Update status and decisions. Stop before implementing actions.

## Phase 3 — direct local actions
Using the validated Phase 2 observations, implement Phase 3 only. Add manual API test controls and gated input dispatch. Build and test, document how to verify local and remote behavior, and update status and decisions. Stop before suppression.

## Phase 4 — optional suppression
Implement only the narrowly scoped opt-in suppression experiment described in Phase 4. Explain limitations and safe rollback. Build and test. Do not claim remote suppression without my manual results. Update status and decisions.

## Phase 5 — mappings
Implement Phase 5 using the validated input signatures. Add configuration tests, build and document usage. Update status and decisions.

## Phase 6 — tray and startup
Implement Phase 6, build and test. Document lifecycle, startup opt-in, reconnect tests and known limitations. Update status and decisions.

## Resume a later session
Read the specification, status and decisions and inspect the existing implementation. Summarize the current state, outstanding blockers and next approved phase before editing. Do not repeat completed work or advance past a manual gate.
