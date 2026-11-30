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

## Initial checkpoint (2026-11-30)

Fork and complete milestone backlog created. Root upstream sources/history preserved.
Pinned submodule: `a465c655e9186caf36d02c4ce36cb4f5e12ee7e5`. Unmodified Windows
engine build succeeded; exact command/hash are in PLAN.md and issue #3.
No .NET application code or tests exist yet. No emulator, video, input, hardware
decoder or real-device check has run. Do not describe milestone 1 or 2 as complete.

Local-only tools: official Go SDK in `.tools/go/bin/go.exe`; .NET 10 SDK is installed
under the current user's `.dotnet` directory but is not the default `dotnet` on PATH
(default installation reports only .NET 8). WSL Ubuntu is present; Go/C compiler were
not found on its PATH. `.tools/` and `artifacts/` are ignored; never commit downloads,
credentials, logs, binaries or machine-specific identifiers.
