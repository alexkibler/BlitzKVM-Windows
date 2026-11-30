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
