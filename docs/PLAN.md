# Windows client implementation plan

Written before Windows application code. Work items and status live in
[fork roadmap #1](https://github.com/alexkibler/BlitzKVM-Windows/issues/1).

## Source baseline and repository layout

Pinned engine: `third_party/blitzkvm` at
`a465c655e9186caf36d02c4ce36cb4f5e12ee7e5` (MIT). Keep it unmodified. The root is
a GitHub fork retaining upstream history and sources; add the new .NET solution
under `windows/` on `windows-client`. Build the engine from the submodule only.
Store any unavoidable future engine change as a small documented patch; none is
needed by the confirmed build.

Sources inspected: `pkg/engineipc/engineipc.go`, `pkg/engine/engine.go`,
`cmd/blitzkvm-engine/main.go`, `pkg/session/controller.go`, `lifecycle.go`,
`autoquality.go`; macOS `EngineProtocol.swift`, `EngineProcess.swift`,
`DeviceWindowController.swift`, `VideoDecoder.swift`, `VideoView.swift`,
`InputController.swift`, `KeyMap.swift`, `AudioPlayer.swift`; upstream
README Development/Architecture and AGENTS.md (which points to README).
These are references in the pinned submodule. Revisit complete relevant methods
before porting each behavior; source review so far focused on the relevant paths.

## Confirmed engine build

On Windows, the official Go 1.27.4 SDK successfully ran:

```powershell
$env:GOOS = 'windows'
$env:GOARCH = 'amd64'
$env:CGO_ENABLED = '0'
go -C third_party/blitzkvm build -o ../../artifacts/engine/blitzkvm-engine.exe ./cmd/blitzkvm-engine
```

Output: 19,736,576 bytes; SHA-256
`f93f922bb2f105a6f2dd359d105272cf17cff3039d58f02ac0952b4d54f5b35d`.
`go.mod` declares Go 1.26.2 and toolchain go1.27.4. This is an actual successful
build without patches, not a claim that the app or emulator has run. An earlier
attempt used an SDK extraction interrupted by the user; re-extracting the official
archive fixed missing standard-library files before the successful build.

## IPC contract

Every frame is a four-byte **big-endian** unsigned length, then one type byte,
then payload. Length includes the type, excludes the length prefix, must be
1 through 16 MiB. Reads must handle arbitrary fragmentation and detect truncation.
Ignore unknown output types safely after validating framing. stdout is binary IPC;
stderr carries JSON log lines and possible Go crash text.

| Direction | Type | Payload |
|---|---|---|
| Engine to app | 0x01 | UTF-8 JSON event |
| Engine to app | 0x02 | 14-byte header, then Annex-B access unit |
| Engine to app | 0x03 | JSON RPC result (`id`, optional `result`, `error`) |
| Engine to app | 0x04 | JSON command completion (`id`, `error`, `invalid`, optional `result`) |
| Engine to app | 0x05 | 16-byte audio header, then one codec/RTP payload |
| App to engine | 0x10 | UTF-8 JSON command |
| App to engine | 0x11 | HID usage u8, pressed u8 |
| App to engine | 0x12 | x i32 BE, y i32 BE, button mask u8; positions 0..32767 |
| App to engine | 0x13 | dx i16 BE, dy i16 BE, button mask u8 |
| App to engine | 0x14 | vertical i8, horizontal i8 |

Video header: codec u8 (1 H.264, 2 HEVC), flags u8 (bit 0 keyframe), RTP timestamp
u32 BE, engine receipt Unix nanoseconds i64 BE. Audio: codec u8 (1 Opus, 2 PCMU),
flags u8 (bit 0 marker), sequence u16 BE, RTP timestamp u32 BE, receipt i64 BE.

Event `snapshot` contains a `snapshot` object with **capitalized Go field names**:
`Phase`, `Status`, `DeviceID`, `CertSHA256`, `HIDReady`, `VideoReady`, dimensions,
quality and other fields. Stats are nested as `stats.stats`, with
`stats.engineDroppedUnits` alongside. Command replies do not prove a session connected.
Known phases: idle, connecting, connected, reconnecting, disconnected, auth_failed,
other_session, rebooting, fatal_error. `connected` follows identity verification.

## Exact launch and connect sequence

1. Locate the helper (Windows: app output folder or `BLITZKVM_ENGINE`). Launch one
   process with redirected stdin/stdout/stderr and no console window. The only
   explicit engine CLI flag is `--log-level`; connection options are IPC commands.
2. Start stdout parsing and stderr logging immediately. The Mac wrapper starts its
   helper, optionally reapplies paused video, then DeviceWindowController calls
   `connectEngine()`. No CLI URL/password and no ready-handshake event are required.
3. Send a framed Command, e.g. the Windows milestone-2 adaptation:

```json
{"id":1,"cmd":"connect","baseURL":"http://127.0.0.1:8080","offerH265":false,"autoQuality":true,"clientRefresh":false,"audio":false,"enableDeviceAudio":false}
```

   Include password, `deviceID` and `certSHA256` when known. Production offers
   H.265 with H.264 still offered; the H.264-only emulator requires `offerH265:false`.
   Manual quality uses `autoQuality:false` and `qualityLevel`. Supported levels:
   minimal, low, balanced, high, maximum. Omit absent optional strings.
4. Observe commandDone but wait for `snapshot.Phase == "connected"` before any
   keyboard, pointer, wheel, paste or other remote input. The engine owns login,
   signaling, WebRTC, HID readiness, identity checks and normal reconnects.
5. Persist first-learned `DeviceID` and `CertSHA256` from a connected snapshot and
   update the remembered connect command used for helper crash recovery.
6. On helper crash, mark disconnected immediately, revoke capture, discard queued
   old input, fail outstanding commands and relaunch with bounded backoff. Replay
   only latest connect/preferences; no keyboard or pointer replay.

Mac connect uses `clientRefresh:!viewOnly`, `audio:playsAudio`,
`enableDeviceAudio:!viewOnly`, optional `noDirectPath:true` when its direct-path
preference is off, and adaptive quality only when not view-only. Windows must
**adapt** these flags: it has no still-refresh planner or audio playback in M2,
so keep clientRefresh/audio/enableDeviceAudio false. Otherwise the device can
delegate refreshes to a planner we do not have, or enable audio we cannot play.

`auth_failed` prompts for a password unless Status contains `locked` (429). Store
new passwords in Windows Credential Manager only after connection succeeds.
`fatal_error` with certificate-changed Status stops before sending the password.
Offer cancel or an explicit trust-new-certificate decision; only the latter may
clear the old certificate pin and reconnect. Never clear a mismatched DeviceID.

## Implementation sequence and boundaries

1. M1 (#3-#6): verified engine, reproducible scripts, portable Core (.NET 10),
   xUnit tests, supervised EngineProcess and bounded emulator console harness.
2. M2 (#7-#13): WinForms x64 HWND, Vortice D3D11 flip swap chain, FFmpeg.AutoGen
   D3D11VA with software recovery, shader NV12 conversion and matching letterbox
   pointer geometry. Always replace pending decoded frames; never queue presentation.
   Preserve predictive decoding order in a bounded compressed queue; overload
   flushes to the next requested keyframe instead of silently dropping references.
3. Keyboard: WH_KEYBOARD_LL only during explicit capture; set-1 scan codes plus
   extended flag to physical USB HID page 0x07. Ctrl+Alt alone, pressed and released,
   releases capture; a third key cancels that gesture. Make gesture configurable.
   Every release/focus loss issues releaseAll; disconnect/crash invalidates local
   pressed state. Include Win, Alt+Tab, Alt+F4 and Ctrl+Esc and a CAD menu command.
4. Devices: atomic portable JSON in APPDATA, stable local credential keys, ordered
   initial address attempts. Certificate and identity pins travel across addresses.
5. M3 (#14-#18): independent audio (Concentus/NAudio WASAPI), upload, serial,
   simultaneous sessions and automatic address roaming. Do not implement implicitly.

## Corrections, adaptations and open questions

- The brief's engine cross-compilation claim is now proven for the pinned source.
- Relative pointer deltas are i16, not i32 (absolute positions are i32).
- The audio header is 16 bytes; snapshot JSON is not camelCase.
- Upstream now has additional host-link/clipboard/password commands; MVP exposes
  only the requested subset and never invokes remote setup/reboot automatically.
- Mac decoder allows 60 queued compressed units to recover bursts. Windows may use
  a smaller explicit bound, but may not drop arbitrary reference frames and keep decoding.
- Upstream documents JetKVM HDMI BT.601 even when HD metadata says BT.709. Start
  with that source-confirmed default; account for frame range and test color bars.
- Engine receipt-to-present timing is **not** end-to-end input or glass-to-glass latency.
- FFmpeg.AutoGen ABI/native DLL version and redistributable license configuration
  still need pinning and verification. No FFmpeg binaries have been downloaded.
- Decide shared D3D device/texture interop versus hardware-frame transfer after
  benchmarking; document copies and measured latency rather than claiming zero-copy.
- WSL Ubuntu exists but its PATH has no Go/C compiler; emulator preparation and
  .NET Linux tests remain to do. No system package installation has been attempted.
- Windows GPU/input manual validation and safe real-device IP/Tailscale validation
  remain outstanding. Never send input to a device attached to this workstation.
