# Continuation entry point

[Fork roadmap #1](https://github.com/alexkibler/BlitzKVM-Windows/issues/1) is the authoritative work log. Work only in this fork on `windows-client`; never post upstream. The user requests continuous implementation/validation until all issues are finished or the usage cap. Read `docs/PLAN.md`, `README_WINDOWS.md`, `windows/AGENTS.md` and `docs/VALIDATION.md`. Preserve the unmodified engine submodule at `a465c655e9186caf36d02c4ce36cb4f5e12ee7e5`.

## Checkpoint — 2026-11-30 (afternoon)

Latest pushed commit: `276f415`. It committed the previously uncommitted renderer recovery/redraw, fresh-session input gating, per-window engine logs and probe diagnostics. It also added `--window-stress` and fixed roaming, which had sent a redundant `reconnect` while a crashed helper was relaunching (plus stale error text after recovery). CI for `276f415` has not been checked (`python .tools/check-ci.py`). App-only change; Core untouched, so the 53/53 Windows/Linux portable results still apply.

Implemented: framed IPC, supervised helper/replay, H.264/HEVC D3D11VA/software, newest-only pooled NV12 frames, D3D11 presentation with redraw/recovery, native keyboard/mouse capture, device store/Credential Manager/pinning, independent session windows, Opus/PCMU WASAPI, media upload/cancel/resume, serial console, ordered-address roaming.

### Evidence gathered this session (all recorded in VALIDATION.md and issues #8/#13/#17)

- TLS emulator (WSL port 8087, fixture password `emulator-test-only`): accepted + pin learned; wrong password → `auth_failed`; wrong pin → `fatal_error` "TLS certificate changed"; wrong device ID → `fatal_error` "a different device answers". 0 frames on all rejections. Reports: `artifacts/rejection-*.json`.
- `--window-stress` (H.264 emulator, hardware and software): 3 resizes, 0 frames while minimized, frames after restore, 1 forced renderer loss recovered with frames after. Reports: `artifacts/window-stress*.json`.
- Two windows, one window's owned helper killed: it recovered (1 restart, 159 frames after), the other was unaffected (0 restarts). Script: scratchpad `multiwindow-crash.ps1` (kills only an engine whose parent is the test's own app PID and which connects to the chosen emulator port).

### Still open (do not claim done)

1. Physical Win+Tab / Win-key acceptance: user has not reported; not claimed. Never automate Win-key shortcuts.
2. #17: manual check that only the focused, captured window sends input with two windows open.
3. #14: physical listening and output-device hot-swap/reconnect. Playback uses NAudio `WithDefaultDeviceStreamRouting` plus a rebuild on `PlaybackStopped` failure; switching the Windows default output device is a user/system action.
4. #8: per-monitor DPI change (no second-DPI monitor) and a BT.601 color-bar accuracy check.
5. #13 distribution: the pinned FFmpeg archive is BtbN "latest" `n8.1.3-1018-g945159fc5b`, LGPLv3 (`--enable-version3`), statically linking ~50 third-party libraries. The exact FFmpeg-Builds recipe commit is not recoverable from the binary, and "latest" assets expire. Before any binary distribution, choose: (a) a reproducible self-built minimal decoder-only LGPL FFmpeg (h264/hevc + d3d11va), so the corresponding source is just the FFmpeg tarball + our configure script, or (b) mirror full source for FFmpeg plus every static dependency. Recommendation: (a). It needs a mingw toolchain (e.g. llvm-mingw in `.tools`, or WSL packages), which requires the user's OK to download/install. No public release is authorized.

## Tools and reproducible checks

- Windows SDK: `$HOME/.dotnet/dotnet.exe` (.NET 10); default PATH has .NET 8. **Set `DOTNET_ROOT=C:\Users\akibl\.dotnet` before running framework-dependent builds**, or the apphost shows a blocking "install .NET" dialog.
- Review builds go to `.tools/app-review` (`dotnet build windows/BlitzKvm.App -c Release -o .tools/app-review`); pass absolute `--engine artifacts\engine\blitzkvm-engine.exe` and `--ffmpeg windows\native\ffmpeg-n8.1-latest-win64-lgpl-shared-8.1\bin` paths. Relative engine paths fail with "Could not start engine".
- Windows Go: `.tools/go/bin/go.exe`. WSL SDKs: `~/.local/share/blitzkvm-dotnet/dotnet`, `~/.local/share/blitzkvm-tools/go/bin/go`.
- Emulators in WSL on the WSL virtual IP, ports 8080–8087 (8086 plain H.264, 8081/8085 HEVC, 8082 Opus, 8083 PCMU, 8087 TLS+password; loopback 8080/8084 for mutation harnesses). Inspect PID/args before cleanup.
- GitHub: no `gh` CLI. `.tools/gh_issue.py view|comment|body|close N [file]` and `.tools/check-ci.py` use the git credential manager without printing tokens. Preserve labels.
- `scripts/build-windows.ps1` packages the self-contained local build; native ABIs/hashes are pinned.

Never commit credentials, real device addresses/IDs, target screenshots, SDKs, native binaries or private environment details.

## Real-device authorization and current app

The user authorized real-device tests against a separate Mac mini target. Credentials stay only in the conversation. Never control or change settings on any KVM targeting this workstation. `artifacts/app-win-x64/BlitzKvm.App.exe` (PID was 24716) was still running for the user's physical shortcut check at this checkpoint. Do not steal its session or overwrite its folder without asking.
