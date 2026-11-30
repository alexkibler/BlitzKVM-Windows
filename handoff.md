# Continuation entry point

[Fork roadmap #1](https://github.com/alexkibler/BlitzKVM-Windows/issues/1) is the authoritative work log. Work only in this fork on `windows-client`; never post upstream. The user requests continuous implementation/validation until all issues are finished or the usage cap. Do not stop for approval between issues.

## Checkpoint — 2026-11-30

Latest pushed commit: `08a9e8e`; its Windows/Linux CI passed. Milestone 1 is complete. Milestone 2 and all milestone 3 features are implemented; remaining acceptance checks and distribution preparation are tracked in issues. Read `docs/PLAN.md`, `README_WINDOWS.md`, `windows/AGENTS.md` and `docs/VALIDATION.md`. Preserve the unmodified engine submodule at `a465c655e9186caf36d02c4ce36cb4f5e12ee7e5`.

Implemented: framed IPC, supervised helper/replay, H.264/HEVC D3D11VA/software, newest-only pooled NV12 frames, D3D11 presentation, native keyboard/mouse capture, device store/Credential Manager/pinning, independent session windows, Opus/PCMU WASAPI, media upload/cancel/resume, serial console, and ordered-address roaming. Latest portable suites: 53 passed on Windows and 53 on Linux.

## Immediate next work

1. Finish renderer resize/recovery acceptance (#8), fresh-session video/input gating, and multiwindow helper-crash isolation (#17). MainForm/VideoRenderer changes for redraw, lost-renderer recovery and fresh-frame gating are currently uncommitted; build passes. Review and validate before committing.
2. Await the user's physical Win+Tab / Ctrl+Alt result in the standalone client. Do not automate Win-key shortcuts: the computer-use skill prohibits it. Alt+Tab/Alt+F4/Ctrl+Esc interception and first-chord release were already checked.
3. Review remaining #9–#13 acceptance. Do not claim complete MVP while manual Win-key acceptance is pending. Update/close individual issues with evidence.
4. Finish dependency notices for a distributable bundle (#13). Current standalone output is a local review build, not a published release. No installer or signed distribution has been produced.
5. Rebuild standalone after its current manual check, or use a different output directory: running native DLLs/executable cannot be overwritten.

## Real-device authorization and current app

The user explicitly authorized repeated real-device tests and confirmed its target is another computer. It now targets a Mac mini. Connection/password details remain only in the user conversation; never copy them into files, commits or issues. Never control/settings/reboot any KVM targeting this workstation.

`artifacts/app-win-x64/BlitzKvm.App.exe` is open for the physical shortcut check, connected directly to the authorized device, initially uncaptured. Do not steal its session with another connection or automate it while the user is checking. The PowerShell launcher waits for it to exit. CLI devices/passwords are not persisted. Do not ask the user to restore the temporary password until testing is finished.

## Tools and reproducible checks

- Windows SDK: `$HOME/.dotnet/dotnet.exe` (.NET 10); default PATH has .NET 8.
- Windows Go: `.tools/go/bin/go.exe` (1.27.4).
- WSL SDKs: `~/.local/share/blitzkvm-dotnet/dotnet` and `~/.local/share/blitzkvm-tools/go/bin/go`; keep tools outside `/tmp`.
- Windows tests: invoke the private dotnet SDK with `test windows/BlitzKvm.Core.Tests -c Release`. Linux tests: same project through the WSL private SDK.
- `.tools/emulator-serve` and `.tools/blitzkvm-engine-linux` are local Linux builds. Several owned emulators listen on ports 8080–8086 for H.264, HEVC, Opus, PCMU, resolution changes, throttled uploads and roaming. Inspect executable/PID before cleanup; never kill unrelated processes.
- Windows-to-WSL WebRTC requires the current WSL virtual address, not localhost forwarding (UDP is not forwarded). Linux mutation harness uses loopback 8080/8084 and verifies emulator identity before sending commands.
- `.tools/check-ci.py` reads latest fork workflow results without printing tokens. GitHub connector tools support issue tracking. Preserve existing issue labels.
- `scripts/build-windows.ps1` packages a self-contained win-x64 local build plus engine/FFmpeg. Select SDK/Go/archive/output with its parameters. Archive SHA-256/ABI are pinned. Reports/fixtures are ignored in `artifacts/`; tools/downloads in `.tools/`.

Never commit credentials, real device addresses/IDs, target screenshots, SDKs, native binaries or private environment details. Local diagnostics are not release evidence unless inspected and summarized honestly.

## Final handoff update — usage-window stop

Latest pushed commit is now `0c9f93e` (validation docs and automatic dependency notice collection). `08a9e8e` CI passed; CI for the newer commit has not been checked. Local Windows App Release build passed after all current edits, with zero warnings/errors. Both portable suites passed 53/53 before the App-only edits.

### Preserve and finish these uncommitted edits

- `windows/BlitzKvm.App/MainForm.cs`: gate pointer capture until a fresh frame belongs to the session; clear/reset old video on session replacement/restart/disconnect; recover a lost renderer with bounded retries. Also fixes an important multiwindow bug: windows for the same saved device previously shared an exclusive log file. Each window now includes its own GUID in the log filename.
- `windows/BlitzKvm.App/VideoRenderer.cs`: redraw cached textures on resize, clear old frame textures on session switch, expose redraw. Native resize/minimize/recovery still needs final UI validation.
- `windows/BlitzKvm.App/VideoProbe.cs`: headless decoder crash test, unique per-probe logs, decoder reset on helper restart; diagnostic phase/pin fields and explicit device/certificate pin flags. Build passed. Do not discard these changes. Review, validate native renderer behavior, then commit referencing #8/#13/#17.

### Latest actual evidence

- Two simultaneous headless native decoders: deliberately killed only first probe's owned engine. First recovered: 259 decoded, 255 consumed, 170 frames after recovery, exactly 1 restart, zero errors. Second continued: 298 decoded, 294 consumed, zero restarts/errors. Reports: ignored `artifacts/decoder-crash-isolation.json` and `artifacts/decoder-unaffected-session.json`. This proves independent engine/decoder recovery; it does not replace a native two-window close/focus check.
- New TLS/password emulator on WSL port 8087: accepted fixture password, learned certificate pin, connected, 89 decoded/85 consumed, zero errors. Report: `artifacts/emulator-tls-accepted.json`. Fixture password is `emulator-test-only` (test data, not a real credential). Next intended checks: wrong password => auth_failed, wrong cert pin => fatal_error, wrong device ID => fatal_error, all with no video/input. These negative integration checks have NOT run yet. Earlier Go and .NET security tests did pass.
- `scripts/collect-licenses.ps1` passed against the actual Go/NuGet graph and both self-contained .NET runtime packs. It writes Go-DEPENDENCIES.txt and Dotnet-DEPENDENCIES.txt to package licenses. FFmpeg corresponding source/build material is still pending before public distribution.

### GitHub tracking state

Closed with evidence: #2–#7, #15, #16, #18, #19. Still open: roadmap #1, #8–#14 and #17. Roadmap was updated with 53/53 Windows/Linux, implemented M3 and remaining acceptance. #14 body now records Opus/PCMU evidence and leaves physical listening/output-device hot-swap/reconnect acceptance open. Update #17 with the new isolated-crash evidence and #13 with TLS results. No public binary release or complete-MVP claim has been made.

### Running resources and manual check

The standalone real-device client was left open for the user's physical Win+Tab/Ctrl+Alt check; no response has arrived. Do not assume that check passed. Do not overwrite its folder or steal its session while it is in use. Headless emulator tests do not focus a window. A WSL TLS emulator on port 8087 was additionally started; inspect owned processes before cleanup. Existing emulator ports 8080–8086 may still run. No changes were made to Windows volume, firewall, device storage or real-target settings during these latest checks.

The user requested this handoff because usage is nearly exhausted. Continue from the current working tree and fork issues; do not restart the project or repeat completed tests without a reason. Real-device temporary credentials are intentionally absent from this file; retrieve them from the user's existing chat or ask privately if unavailable.
