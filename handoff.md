# Continuation entry point

GitHub issues replace the running local handoff as the authoritative work log:
[roadmap #1](https://github.com/alexkibler/BlitzKVM-Windows/issues/1).
All Windows work belongs to this fork. Do not create issues or PRs upstream.

## How to continue

1. Work on `windows-client`. Read the fork's open issues and latest comments.
2. Start with [#4](https://github.com/alexkibler/BlitzKVM-Windows/issues/4), then
   [#5](https://github.com/alexkibler/BlitzKVM-Windows/issues/5) and
   [#6](https://github.com/alexkibler/BlitzKVM-Windows/issues/6).
3. Read [docs/PLAN.md](docs/PLAN.md) before writing app code. Keep the engine
   submodule pinned and unmodified. Put .NET projects under `windows/`.
4. Mark an issue in progress before working, record commands/results/blockers in
   its body/comments, and close only after acceptance criteria are met. Reference
   fork issue numbers in small commits. Update roadmap checklist when closing work.
5. Never send input/settings/reboot to a real JetKVM attached to this workstation.
   Use the emulator. No real hardware was contacted during initial setup.

## Current checkpoint (2026-11-30)

Fork and complete milestone backlog created. Root upstream sources/history preserved.
Pinned submodule: `a465c655e9186caf36d02c4ce36cb4f5e12ee7e5`. Unmodified Windows
engine builds; scripts and .NET 10 solution exist. Commits 8cac694 (Core/harness),
20bf50a (Windows app), c8ea66a (capture-gesture regression fix).

38 portable tests passed on Windows; 34 passed on WSL Linux before the latest
injected-modifier cases were added. Tests include fake-helper crash
recovery and pending-command failure. Windows harness against WSL emulator received
201 H.264 units and recovered from a killed helper. Linux emulator input logs
confirmed key down/up, absolute pointer/buttons, wheel and empty keyboard report.
Windows harness also connected to the user-authorized real JetKVM. The user has
confirmed its target is a separate computer and subsequently replaced the target;
real-device input testing is now authorized. Keep connection details/credentials
out of issues and commits; obtain them from the ongoing user conversation.

Windows app successfully displayed real-device 1920×1080 H.264 using D3D11VA
(observed around 55–60 fps) and software decoding (369 displayed, 390 decoded,
zero decode errors in a bounded diagnostic). Receipt-to-present timing is not
glass-to-glass latency. Hardware frames currently download to CPU and upload to D3D.

Click-to-capture worked; Ctrl+Alt initially failed with injected events. A regression
test found CaptureGesture.Cancel was invalidating the next chord after a mouse
click, fixed in c8ea66a. Native hook inspection also found injected scan codes
could be zero; f8bdb8d adds MapVirtualKey fallback and modifier tests. The rebuilt
app released on the first Ctrl+Alt chord. Captured Alt+Tab, Alt+F4 and Ctrl+Esc
were intercepted; focus loss released capture. Do not claim Win-key manual
acceptance yet. Device CRUD, Credential Manager, trust
dialogs, menus and video recovery need broader validation. M3 is not implemented.
The supervisor now ignores stale connected snapshots before the latest connect
ack and enforces view-only flags on the generic command path too. A negative
control disabling the snapshot guard failed both fake-process tests as expected;
restoring it returned all 38 tests to green. H.265 test-pattern replay is being
checked through a second WSL emulator; see artifacts/hevc-hardware.json.
Local diagnostic reports are ignored under artifacts; never publish screenshots
of the real target desktop. GitHub issues need updated completion evidence as
checks finish. Do not describe M2 as complete.

Local-only tools: official Go SDK in `.tools/go/bin/go.exe`; .NET 10 SDK is installed
under the current user's `.dotnet` directory but is not the default `dotnet` on PATH
(default installation reports only .NET 8). WSL Ubuntu now has build-essential and
curl installed; its user-local Go/.NET SDKs live under ~/.local/share/blitzkvm-tools
and ~/.local/share/blitzkvm-dotnet. Emulator binary: .tools/emulator-serve (Linux);
helper: .tools/blitzkvm-engine-linux. Keep persistent tools out of /tmp because WSL
clears it when the distro restarts. Bind emulator HTTP to its WSL virtual address
for Windows testing; localhost TCP forwarding does not forward WebRTC UDP.
`.tools/` and `artifacts/` are ignored; never commit downloads,
credentials, logs, binaries or machine-specific identifiers.
