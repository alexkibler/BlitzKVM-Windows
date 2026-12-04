# BlitzKVM Windows client

Native Windows 10/11 x64 JetKVM client in C# / .NET 10. This repository is
a fork of [wottpal/blitzkvm](https://github.com/wottpal/blitzkvm). Upstream code and
history are preserved; Windows development takes place on `windows-client`.

## Work tracking

[Roadmap issue #1](https://github.com/alexkibler/BlitzKVM-Windows/issues/1) is the
entry point for planned, active and completed work. Each implementation issue has
acceptance criteria and a milestone. Use `status: planned`, `status: in progress`
and `status: completed`; close only work with recorded completion evidence.
All issues, comments and PRs for this port belong to **this fork**, never upstream.

Read [docs/PLAN.md](docs/PLAN.md) before app implementation. [handoff.md](handoff.md)
records the continuation entry point; GitHub issues are the authoritative work log.

## Current verified result

The unmodified Go engine builds for Windows x64 with cgo disabled. The .NET 10
solution, supervised IPC wrapper, console harness and initial Windows video/input
application are implemented. Core tests, emulator connection/input and helper crash
recovery have run. Real-device H.264 D3D11VA decode and D3D11 presentation have run;
broader MVP acceptance remains in progress. See the roadmap for current evidence.
Audio, serial, media upload/cancel/resume, independent session windows and automatic
address roaming are implemented. [Validation notes](docs/VALIDATION.md) separate
observed results from remaining manual/hardware and distribution checks.

Engine source is pinned as a submodule at `third_party/blitzkvm`, revision
`a465c655e9186caf36d02c4ce36cb4f5e12ee7e5`. No engine patch is required.
The fork's root upstream sources remain for ancestry and reference; Windows builds
must use the pinned submodule, not the duplicate root Go sources.

## Prerequisites and engine build

- Windows 10/11 x64 for the application; .NET 10 SDK for C# development.
- Go capable of obtaining the `go1.27.4` toolchain pinned by the submodule.
- Git with submodule support.
- Linux/WSL/macOS with Go and a C compiler for the upstream cgo/OpenH264 emulator.

```powershell
git clone --branch windows-client --recurse-submodules https://github.com/alexkibler/BlitzKVM-Windows.git
cd BlitzKVM-Windows
$env:GOOS = 'windows'
$env:GOARCH = 'amd64'
$env:CGO_ENABLED = '0'
go -C third_party/blitzkvm build -o ../../artifacts/engine/blitzkvm-engine.exe ./cmd/blitzkvm-engine
```

## Build and run the Windows app

```powershell
cd windows
dotnet build BlitzKvm.sln
cd ..
./scripts/build-engine.ps1
./scripts/prepare-native.ps1
dotnet ./windows/BlitzKvm.App/bin/Debug/net10.0-windows/BlitzKvm.App.dll
```

If a newer SDK is installed outside PATH, invoke that SDK's `dotnet` executable.
`windows/global.json` selects .NET 10. Go can be selected with `build-engine.ps1 -Go <path>`.
On Linux/macOS, `sh scripts/build-engine.sh` cross-compiles the Windows helper.
The output folder can be overridden in either script.

For a self-contained local build (no separate .NET runtime installation needed):

```powershell
./scripts/build-windows.ps1
./artifacts/app-win-x64/BlitzKvm.App.exe
```

`build-windows.ps1` accepts `-Dotnet`, `-Go`, `-FfmpegDirectory`, `-FfmpegArchive` and
`-OutputDirectory`. It publishes win-x64, builds the pinned helper, verifies/copies
FFmpeg, and collects linked Go, resolved NuGet and .NET runtime notices. Close an app
before rebuilding its folder, or select another output directory. No installer,
signing or public release has been produced.

FFmpeg.AutoGen is pinned to **8.1.0**, Vortice bindings to **3.8.3**. Required ABI:
avcodec-62.dll, avutil-60.dll and swscale-9.dll; the runtime validates major ABIs.

**Redistributable FFmpeg (use for any package others receive).** Build the minimal
LGPL-2.1+ FFmpeg 8.1.3 on x86_64 Linux or WSL, then package with it:

```bash
scripts/build-ffmpeg.sh /mnt/c/path/to/repo/windows/native/ffmpeg-minimal
```

```powershell
./scripts/build-windows.ps1 -FfmpegDirectory windows/native/ffmpeg-minimal -OutputDirectory artifacts/app-win-x64-lgpl
```

The script downloads pinned, SHA-256-verified FFmpeg 8.1.3 (release-key signed),
NASM 3.02 and llvm-mingw 20261117 into `~/.local/share/blitzkvm-ffmpeg`, installs
nothing system-wide, and builds only the H.264/HEVC decoders, D3D11VA and swscale with
no external libraries. It refuses GPL or nonfree configurations. The resulting DLLs
import only Windows system/UCRT libraries. Packaging copies the LGPL text, FFmpeg
`LICENSE.md` and `BUILD-INFO.txt` to `licenses/FFmpeg/` and the release tarball plus
build script to `source/FFmpeg/`, so the corresponding source travels with the binaries.

**Local review only.** Without `-FfmpegDirectory`, `prepare-native.ps1` uses the
third-party FFmpeg-Builds archive `ffmpeg-n8.1-latest-win64-lgpl-shared-8.1.zip`
(SHA-256 `7f94eabdb39b346b705bd10a1f72c4327a7c7c026cbd5c20a2b0f019a30b5f59`). That
LGPLv3 build statically links many third-party libraries and its exact recipe commit
is not recorded, so it is not redistributed. Its "latest" URL is mutable; the hash
check deliberately fails if the content changes.
No FFmpeg native binaries are committed. See THIRD_PARTY_NOTICES before distribution.

**Scrolling.** Session → Scroll sets **Invert scroll direction** and a sensitivity
multiplier (0.25x–4x, default 1x). Both are local preferences, saved per device when
the device is saved; command-line sessions keep them only for that window. Fractional
trackpad/high-resolution wheel movement accumulates, and reversing direction takes
effect immediately.

For a direct development connection, pass `--address http://192.168.1.40`.
The password can be supplied through `BLITZKVM_PASSWORD` (never a command-line
argument); otherwise the app prompts on authentication failure. CLI connections
are temporary and do not persist a device or password. Saved devices use APPDATA
JSON and Windows Credential Manager. `--view-only` disables input and device
quality changes. `--no-quality` permits input without applying stream quality settings.
`--software` forces software video decode; `--h264` offers only H.264 for the emulator.
`BLITZKVM_ENGINE` and `BLITZKVM_FFMPEG` override helper/native library locations.

Audio uses Concentus 2.2.3 (Opus), PCMU decoding and NAudio 3.3.0 WASAPI with a
small independent RTP reorder buffer. Two toggles in the Session menu:

- **Receive audio** plays the device's audio on this PC. Saved per device.
- **JetKVM audio output** shows and changes the JetKVM's own (persisted) audio
  setting, read and set through the engine's `rpc` pass-through
  (`getAudioConfig`/`setAudioConfig`); the engine stays unmodified. Turning it on
  reconnects, because the device only sends audio to a new connection. If the
  JetKVM's USB audio function is off, the firmware keeps audio off and the app says so.

Turning Receive audio on while the JetKVM's audio is off asks once per device
whether to turn it on. The answer and any later change from the menu are saved,
so later connections neither turn it back on nor ask again. View-only sessions
cannot read or change the device setting.
For diagnostics, `--audio --audio-muted` decodes and sends silence to WASAPI;
it does not change Windows volume settings. Audio stays off by default.

Click inside video to capture; press/release Ctrl+Alt alone to release. The device
editor offers alternative release gestures. Focus loss and local menus release capture.
Captured video keeps a local crosshair visible even if HDMI omits the target's
cursor. Movement is coalesced to the newest position per UI tick; button changes
flush the last drag position and send immediately. This avoids a motion backlog
without dropping click/drag transitions. Release discards pending movement.
Ctrl+Alt+Del is sent from Session, since Windows reserves the physical sequence.
Latency displayed is engine receipt to presentation, not end-to-end input latency.
Hardware decode currently downloads NV12 to CPU memory before GPU texture upload;
it does not claim zero-copy presentation. Decode backlog is bounded to four units
and recovery skips to a requested keyframe.

Devices → New session window opens an independent engine, decoder and input
capture. Device edits keep an ordered address list; the client probes without
credentials and roams to a reachable address. It returns to earlier addresses
only while idle, preserving identity/certificate pins. Authentication, trust and
another-session errors pause automatic moves. A pinned HTTPS device cannot
silently fall back to HTTP. No tailnet-specific service is needed for MagicDNS
names already resolvable by Windows.

Session → Virtual media uploads with progress/cancel and lists/mounts/ejects
images. Interrupted uploads can resume through the engine. Session → Serial
console offers extension/baud controls, text terminators and Ctrl+C/D. Closing
or replacing a session closes its tool windows; closing an upload cancels it.

## Tests and emulator harness

```powershell
dotnet test windows/BlitzKvm.Core.Tests/BlitzKvm.Core.Tests.csproj
dotnet run --project windows/BlitzKvm.Harness -- --engine artifacts/engine/blitzkvm-engine.exe --h264 --seconds 15
```

In Linux/WSL, run `go run ./test/emulator-serve` from the engine submodule. For
input logs use `go run ./test/emulator-serve serve --log-inputs`. (Flags belong to
the `serve` subcommand, even though running with no subcommand also starts it.)
`--crash-test` kills only the harness's helper and verifies reconnection. Harness
input checks require explicit `--emulator-input` and a loopback address on port 8080.
`--emulator-extras` verifies serial echo and media operations using an owned
fixture; `--cancel-upload-test` also verifies throttled cancellation/resume. These
mutation checks require emulator identity and loopback port 8080 or 8084.

The app's `--seconds <n> --report <file>` writes bounded local diagnostic results.
`--decode-only --view-only` runs a native decoder probe without opening/activating
a window; `--consume-delay-ms <n>` exercises newest-frame replacement. Use
`--decode-delay-ms <n>` for deliberate overload and `--inject-decode-error` only
against a test stream. `--second-address <url>` opens a second independent window
for emulator checks. `--window-stress` (with `--seconds 15`) resizes, minimizes and
restores without activation and forces renderer recovery; the report fails if no
frames follow restore/recovery or any are drawn while minimized. Reports may contain diagnostic error text; review before
sharing and never publish private target information.

Windows-to-WSL testing must use the WSL virtual IPv4 address, with the emulator
bound to that specific address using `serve --listen <WSL-IP>:8080`; Windows localhost
TCP forwarding does not forward WebRTC UDP loopback. The upstream engine deliberately
restricts ICE to loopback for localhost URLs. Do not change firewall rules to work
around this. Run the input harness inside WSL against loopback, or use a same-host
Linux emulator and helper. The portable tests run on Linux too.

## Development safety

Develop against the emulator at `http://127.0.0.1:8080`, not a real JetKVM attached
to the workstation running this client. Never send input before the engine reports
`connected`. Real-device input/settings/reboot must never target this workstation.
Real-device tests require a target other than the workstation running the client.

## Licenses

The upstream [MIT license](LICENSE) and notices are preserved. New Windows-specific
work uses [windows/LICENSE](windows/LICENSE). See [THIRD_PARTY_NOTICES](THIRD_PARTY_NOTICES).

## Debugging video stalls

Use **Diagnostics > Verbose logging** to turn detailed logging on/off for that
window, **Mark a video stall** to insert a bookmark, and **Open log folder** to
find the trace. `--verbose-logging` enables it at launch. The status bar shows
`LOGGING`, pause counts (gaps at least 250 ms) and compressed-queue reset counts;
`LOG ERROR` means the trace could not be written.

Each window/run gets a folder under `%LOCALAPPDATA%/BlitzKvm/diagnostics`, with
four rotating JSONL files of about 8 MiB each. Logging is off by default, writes
on a background worker with a bounded queue, counts dropped log records, and
flushes on normal close. Files from previous runs remain for comparison.

Trace events cover frame arrival (RTP timestamp, byte count, keyframe flag), queue
resets/keyframe waits, decode, GPU download, texture upload and DXGI presentation.
An independent one-second heartbeat records UI responsiveness, frame counts,
network/input timings, CPU, memory and GC activity even if the UI is blocked.
Only metadata is logged: no passwords, device addresses/identities, video/audio
payloads, typed keys, clipboard or serial contents. Exception categories/HRESULTs
are recorded instead of potentially sensitive exception messages.

Reports include arrival/decode/presentation gap summaries and lifetime pause/reset
counts. A low receipt-to-present average alone does not prove smooth playback:
dropped compressed reference frames can leave the decoder waiting for a keyframe
without adding a high-latency sample.
