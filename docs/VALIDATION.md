# Windows client validation

Observed on Windows with the pinned, unmodified engine, 2026-11-30. These are
bounded development checks, not certification across every supported GPU/OS.
GitHub issue checklists remain the acceptance source of truth.

## Portable engine/session logic

- 53 xUnit tests passed on both Windows and Linux: framing/fragmentation, scan-code/HID mapping,
  release gestures, letterbox math, device-store concurrency, credential binding,
  audio RTP reorder/loss/wrap, serial filtering, roaming and certificate probes.
- Fake helper checks cover crash/restart, pending command failure, replay and
  stale connected snapshots before connect acknowledgement/after disconnect.
  Removing the snapshot guard made the relevant tests fail; restoring it passed.
- TLS probes check identity/pins without credentials or redirects. An attacker
  appending a trusted CA without a valid chain is rejected. Disabling chain
  validation made the attacker test fail. The restored implementation passed.
- Selected upstream Go session TLS/identity tests passed under WSL. No engine
  modifications were needed. Windows Credential Manager fixture write/read/delete
  passed using an owned temporary entry.
- GitHub Windows/Linux build and tests passed for commit `08a9e8e`.
- TLS/password emulator (fixture password only): correct password learned a
  certificate pin and displayed video (89 decoded / 84 consumed). Wrong password
  ended `auth_failed` ("authentication failed"); a wrong certificate pin and a wrong
  device ID each ended `fatal_error` ("TLS certificate changed" / "a different device
  answers at this address"). All three rejections: not connected, 0 decoded frames.

## Video and presentation

| Check | Observed result |
|---|---|
| Real-device H.264, 1920×1080 | D3D11VA, roughly 55–60 displayed fps |
| Forced-software real-device H.264 | 390 decoded / 369 displayed, 0 errors |
| Emulator HEVC hardware | 169 decoded / 167 displayed, 0 drops/errors |
| Emulator HEVC software | 140 decoded / 140 displayed, 0 drops/errors |
| Artificial 80 ms decoder delay | 45 frames, 90 compressed drops, bounded recovery |
| Corrupted H.264 access unit | 1 decode error; recovered with software, 166 displayed |
| HEVC resolution changes | 238 decoded / 237 displayed, 2 changes, 0 errors |
| Pooled newest-frame slow consumer | 120 decoded, 49 hardware / 51 software consumed, 0 errors |
| Two independent windows | 138 / 140 displayed, both 0 decode errors |
| Standalone self-contained build | Launched and displayed real-device D3D11VA video |
| Native resize ×3, minimize/restore, forced renderer loss (D3D11VA) | 0 drawn while minimized, 30 after restore, 1 recovery, 42 after; 0 errors |
| Same, forced software decode | 0 while minimized, 30 after restore, 1 recovery, 39 after; 0 errors |
| Two windows, one window's owned helper killed | Crashed window: 1 restart, 159 displayed after; other: 289 displayed, 0 restarts; 0 errors |

Observed receipt-to-present timing was commonly 6–23 ms under normal load. This
excludes capture, encoding and transport before engine receipt; it is not
glass-to-glass latency. Hardware-decoded frames currently download to CPU and
upload to D3D11 textures. Presentation is not zero-copy. Compressed backlog is
bounded to four units; only the newest decoded frame is retained. NV12 buffers
use ArrayPool and are returned on replacement/reset/disposal.

`--window-stress` resizes, minimizes and restores without activating the window,
then forces a renderer loss; recovery rebuilds the swap chain, resets the decoder
and gates pointer capture until a fresh frame is presented. A real GPU device-removed
event was not induced. Per-monitor DPI changes and physical Win-key checks still
need their final acceptance entry. The multiwindow check also fixed roaming issuing
a redundant reconnect while a crashed helper was relaunching. WARP fallback exists but has not been forced on a
machine without hardware D3D11. Cross-monitor DPI hardware was not available.

## Input

- Windows/Linux harness connected to the emulator; Linux logs verified HID usage
  4 down/up, pointer edges/buttons, wheel, and empty keyboard reports.
- Emulator checks sent Ctrl+Alt+Del, paste, keyframe requests, every quality level,
  Auto, and releaseAll. No real-target storage/reboot operations were performed.
- Native app click capture, first Ctrl+Alt chord release, captured Alt+Tab,
  Alt+F4, Ctrl+Esc and focus-loss release were checked on the authorized separate
  target. First-chord and injected scan-code-zero regressions were fixed and
  covered by portable tests.
- Physical Win+Tab remains pending user confirmation. It cannot be replaced by
  simulated Win-key input under the current computer-use skill.

## Later capabilities

- Opus tone: 302 packets, 289920 samples, decoded peak 2934, 0 errors; video kept
  playing. PCMU tone: 249 packets, 239040 samples, peak 8316, 0 errors. Diagnostics
  feed silence to WASAPI after measuring decoded PCM; no Windows volume change.
  Physical listening and output-device hot-swap were not separately verified.
- Serial extension enable/settings and send/echo passed against the emulator.
  ANSI escape filtering and bounded malformed sequences have portable tests.
- Owned media fixture upload/list/mount/eject/delete passed against the emulator.
  A throttled 16 MiB upload was cancelled, its partial offset checked and resumed
  successfully. The UI has no delete action; test cleanup deleted only its fixture.
- Preferred-address startup fallback/return: 567 decoded, 566 displayed, 3
  connection attempts, 1 active move, returned to index 0, 0 errors.
- Active-address outage/recovery: 827 decoded, 826 displayed, 3 attempts, 2 moves,
  returned to index 0, 0 errors. Probes never authenticate or open WebRTC; identity
  and TLS pins persist across moves. No actual tailnet was supplied for testing.

## Distribution limits

The local package is self-contained win-x64 and includes the Go engine, pinned
FFmpeg shared DLLs and principal license texts. The package script also collects
linked Go dependencies, NuGet transitive notices and exact .NET runtime-pack
notices. The collector passed using the actual local package graph and runtime.
FFmpeg source/build material still requires completion before publishing.
No installer, signing or public binary release has been produced. Saved trust and
password dialogs were source-reviewed; authentication UI is not automated.
