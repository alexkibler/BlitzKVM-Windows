# Continuation entry point

[Fork roadmap #1](https://github.com/alexkibler/BlitzKVM-Windows/issues/1) is the authoritative work log. Work only in this fork on `windows-client`; never post upstream. The user requests continuous implementation/validation until all issues are finished or the usage cap. Read `docs/PLAN.md`, `README_WINDOWS.md`, `windows/AGENTS.md` and `docs/VALIDATION.md`. Preserve the unmodified engine submodule at `a465c655e9186caf36d02c4ce36cb4f5e12ee7e5`.

## Checkpoint — 2026-11-30 (afternoon)

Latest pushed commits: `276f415` (renderer/validation), `9ac9607` (minimal LGPL FFmpeg). It committed the previously uncommitted renderer recovery/redraw, fresh-session input gating, per-window engine logs and probe diagnostics. It also added `--window-stress` and fixed roaming, which had sent a redundant `reconnect` while a crashed helper was relaunching (plus stale error text after recovery). CI for `276f415` has not been checked (`python .tools/check-ci.py`). App-only change; Core untouched, so the 53/53 Windows/Linux portable results still apply.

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
5. #13 distribution: done in `9ac9607`. `scripts/build-ffmpeg.sh` builds the minimal LGPL FFmpeg 8.1.3 (WSL work dir `~/.local/share/blitzkvm-ffmpeg`, Windows copy `windows/native/ffmpeg-minimal`). Package with `build-windows.ps1 -FfmpegDirectory windows/native/ffmpeg-minimal -OutputDirectory artifacts/app-win-x64-lgpl` (built and smoke-tested). Installer/signing only if a release is ever authorized; none is.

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

## Responsiveness follow-up — issue #20

User returned after usage reset: keyboard focus works; significant latency and no visible cursor reported. Current changes keep a native local crosshair visible, coalesce pointer movement while preserving button transitions, add bounded stage/input/network timings, and wake presentation immediately from the decoder through one pending UI callback. This cut observed receipt-to-Present mean from 12.77 to 5.32 ms (p95 20.20 to 6.86 ms) on sequential real-device checks. This is NOT end-to-end latency. See docs/VALIDATION.md. Native emulator click/drag/Ctrl+Alt release passed; 55 tests passed Windows/Linux.

Important: real video now shows a Windows terminal rather than the previously confirmed Mac desktop. No real input was sent in this follow-up. User was asked to reconfirm the target is a different computer; keep all real checks view-only pending that answer. Also asked what kind/amount of delay they observe; no answer yet. User's broad report that keyboard focus works does not establish every Win-key shortcut passed.

Issue #20 remains active until user-visible cursor/latency verification is complete. Build the current self-contained package into artifacts/app-win-x64-responsiveness using minimal FFmpeg; do not send the user back to the old artifacts/app-win-x64 build from this morning. All diagnostic windows in this follow-up were bounded and should have closed; verify process state before further sessions.

Package checkpoint: f77914a committed and pushed. Fresh self-contained artifacts/app-win-x64-responsiveness built successfully with bundled minimal FFmpeg/source/notices; its native D3D11VA smoke test connected to emulator, decoded 74 frames, consumed 70, zero drops/errors. GitHub CI for f77914a was in progress when last checked. Roadmap #1 and keyboard #9 updated with current evidence; #20 remains open for real user-visible verification. Do not mistake the newly built package for the older morning build.

Additional native two-window acceptance passed with the fresh package: captured A in first emulator, focused second and observed first uncaptured/second uncaptured, explicitly captured second and sent B, closed second while captured; first stayed connected/uncaptured/rendering. Reports displayed 1229/1328 frames, both zero errors/restarts, mean receipt-to-Present 3.19/3.02 ms. Together with prior crash isolation this closes #17. f77914a GitHub CI is now green. No real input was used; target reconfirmation and user retest of #20 remain pending.

User reconfirmed the current Windows target is a DIFFERENT machine; real-input authorization is current again. Fresh package taskbar blank-area click put remote cursor at expected position; Ctrl+Alt released capture. No terminal text/commands entered. Diagnostic window closed cleanly. 3012 presented/3015 decoded, zero errors/restarts, 132 compressed drops (startup vs later not yet separated). Final receipt-to-Present mean 5.80 ms/p95 7.22; input-to-pipe mean 0.091 ms/max 0.165. Do not infer that low per-frame latency excludes intermittent freezes: next useful diagnostic is presentation-gap and decoder-overflow counts, especially if user still reports lag. #20 remains open for the user's retest in artifacts/app-win-x64-responsiveness. CI f77914a passed. Working tree clean at this checkpoint except this handoff update.

## December 1 - intermittent stalls and verbose logging (#20)

User reports the visible local cursor works but video updates only every few
seconds. Added Diagnostics menu: Verbose logging, Mark a video stall, Open log
folder; --verbose-logging enables on launch. Metadata-only JSONL under local app
data/BlitzKvm/diagnostics, 4 x ~8 MiB per window/run, bounded asynchronous writer,
independent heartbeat so UI freezes are observable. No target addresses/IDs,
credentials, key contents or media payloads. Previous run folders remain locally.

Also fixed four-unit compressed queue resetting on short bursts: now bounded by
60 units/32 MiB/250 ms local age. Identical-instrumentation emulator comparison
(1080p, requested 60 fps, GOP120, 200ms hold every2s, 22s): resets 9 to 1, decoded
pauses>=250ms 8 to 0, decoded 810 to 1001; remaining reset during GPU startup.
Details in docs/VALIDATION.md; real usability remains unverified/open.

59 tests passed Windows/Linux. Native verbose decoder test parsed thousands of
records with zero logging drops and zero decode errors. Computer-use menu test
was interrupted by physical Escape; no further UI automation occurred. A blank
BlitzKVM debug-build window may remain open from that test; it has no real session.
The old responsiveness build is left intact. Fresh final package is
artifacts/app-win-x64-diagnostics; desktop shortcut should target it with verbose
logging enabled for the user's retest. No real session was stolen during tests.

## December 4 - text encoding, right Shift, scroll settings (#9, #21)

`1020501`: (1) Menu/status mojibake came from two Windows-1252 `·` bytes Codex wrote into MainForm.cs, which made Roslyn decode the whole file as Windows-1252. Fixed; `ScrollTests.WindowsSourcesAreValidUtf8` now fails on any non-UTF-8 Windows source (negative control passed). When editing with PowerShell, write UTF-8 explicitly. (2) Right Shift and Num Lock arrive from WH_KEYBOARD_LL flagged extended; both are mapped now, plus a left/right modifier virtual-key fallback. Needs the user's real-target retest. (3) Session → Scroll: invert + 0.25x–4x sensitivity, per device (#21, created this session).
74/74 tests on Windows and Linux. Fresh package: `artifacts/app-win-x64-scroll` (minimal FFmpeg; emulator smoke test 87 decoded, 0 errors). The user's client from `artifacts/app-win-x64-diagnostics` was running and left untouched. WSL emulators had stopped; only 8086 was restarted (`.tools/emulator-serve serve --listen <WSL-IP>:8086`).
Upstream check: `wottpal/blitzkvm` main is still v0.4.3 = our engine pin; nothing new to fold in. Candidate Mac-app features not yet ported: per-device modifier profile (Mac/Windows key swapping), display scaling modes, clipboard sync.

## December 4 (later) - audio toggles (#14)

`4865859`: Session → Receive audio (saved per device) and Session → JetKVM audio output (real on/off of the device's persisted setting via the engine's existing `rpc` pass-through: `getAudioConfig`/`setAudioConfig`). The user asked about adding this to the engine and accepted carrying a fork, but no engine change was needed; the submodule stays pinned and unmodified. Device fields: `ReceiveAudio`, `AutoDeviceAudio` (null = not asked). Harness `--emulator-extras` now round-trips device audio (passed on Linux, emulator log confirmed). Package: `artifacts/app-win-x64-audio`. Native menu flow and physical listening are still unverified. Loopback emulator for the Linux harness: script pattern in this session's scratchpad (start `.tools/emulator-serve serve --listen 127.0.0.1:8080 --ice-loopback-only --log-inputs` only if the port is free; avoid `pgrep -f` self-matches).
