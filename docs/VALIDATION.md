# Windows client validation

## Responsiveness follow-up — issue #20

The user confirmed keyboard focus works, and reported significant latency and a
missing mouse cursor. Captured input now keeps a native local crosshair visible;
it does not depend on HDMI carrying a cursor. Mouse movement uses one pending
position per UI tick. Button transitions first flush the final drag movement;
release/session changes discard pending movement. A 10000-move regression check
preserves all button transitions while coalescing motion. All 55 portable tests
passed on Windows and Linux, including nested transport-stat parsing/input timing.

Emulator native click/drag and first Ctrl+Alt release passed with 18 input frames,
5 moves coalesced, mean UI-enqueue-to-pipe-write 0.114 ms/max 0.200 ms, no video
errors/drops. Screenshot capture does not establish physical cursor visibility;
user confirmation remains pending for the changed native cursor behavior.

Real-device view-only H.264 1920×1080 timing before immediate decoder wakeup:
mean receipt-to-Present 12.77 ms, p95 20.20 ms; decoded-to-Present mean 8.68 ms.
After waking one coalesced UI callback per available frame: 965 decoded and
presented, mean receipt-to-Present 5.32 ms, p95 6.86 ms; decoded-to-Present mean
0.99 ms, p95 2.06 ms. No decode errors; 40 compressed units were dropped during
startup/recovery. Network RTT about 1.43 ms, jitter 0.71 ms, no packet loss in
the final sample. These bounded sequential runs are not a controlled physical
end-to-end benchmark, and exclude all delay before engine receipt and after the
Present call. The user's larger latency report is not yet considered resolved.

The feed now shows a Windows terminal rather than the previously confirmed Mac
desktop. No real-device input was sent during this follow-up. Reconfirmation that
the target is a separate computer is pending before further real input tests.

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
bounded to 60 units / 32 MiB / 250 ms of local queue age; only the newest decoded frame is retained. NV12 buffers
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

`scripts/build-ffmpeg.sh` built minimal LGPL-2.1+ FFmpeg 8.1.3 in WSL in about two
minutes: avcodec-62 (3.6 MB), avutil-60 (0.9 MB), swscale-9 (1.7 MB), importing only
KERNEL32, bcrypt and UCRT API sets. config.mak showed GPL, version3 and nonfree
disabled; H.264/HEVC decoders, D3D11VA hwaccels, x86 assembly and w32threads enabled.
With these DLLs: H.264 hardware 112 / software 119 frames, HEVC hardware 88 / software
118, 2 resolution changes, injected corruption gave 1 error and recovered via software,
window stress passed, slow consumer 120 decoded / 81 consumed; otherwise 0 decode
errors. HEVC hardware dropped 29 compressed units at startup in some runs; the
third-party archive showed the same 29 on one of two comparison runs.

The `-FfmpegDirectory` self-contained package launched with its bundled engine and
FFmpeg and decoded via D3D11VA. It carries `licenses/FFmpeg/` and `source/FFmpeg/`
(tarball plus build script), plus collected Go, NuGet and .NET runtime notices. The
FFmpeg build has not been repeated on a clean machine. No installer, signing or
public binary release has been produced. Saved trust and password dialogs were
source-reviewed; authentication UI is not automated.

## December 1 stall and logging follow-up (#20)

User confirms the local cursor is visible, but reports only a frame every few
seconds; real usability acceptance remains open. The old four-unit compressed
queue can reset on harmless delivery bursts and then discard dependent frames
until a keyframe. The revised queue preserves predictive order across short
bursts, with caps of 60 units, 32 MiB and 250 ms of local queue age. Actual overload
still clears references and requests a keyframe. A pending decoder flush is now
preserved while the queue is empty.

Native controlled comparison: emulator H.264 1920x1080, requested 60 fps, GOP 120,
200 ms RTP hold/burst every 2 s, 22 s per run. Identically instrumented builds:

| Queue | Decoded | Dropped compressed units | Queue resets | Decoded gaps >=250 ms |
|---|---:|---:|---:|---:|
| Four units | 810 | 195 | 9 | 8 |
| Revised bounds | 1001 | 111 | 1 | 0 |

The remaining reset happened during ~310 ms GPU codec initialization. The revised
run's maximum decoded gap was 219 ms, consistent with the emulator's imposed hold.
This identifies a reproducible failure mode, not the verified cause of the user's
real-device stall. No real session was interrupted or reconnected for these tests.

Verbose logging native decoder check (12 s on the same emulator): 464 decoded,
431 consumed, 0 decode errors, 0 decoded pauses >=250 ms, 0 dropped log records;
all JSONL records parsed, including arrival/decode/GPU-download/keyframe events
and clean shutdown. 59 tests passed on Windows and Linux, including logging
opt-in/toggle, concurrent writers/shutdown flush, rotation and disk-failure handling.
The native menu interaction check was stopped by physical Escape before any menu
click; desktop interaction ceased. The menu toggle itself remains manually unverified.
