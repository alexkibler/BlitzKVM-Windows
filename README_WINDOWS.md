# BlitzKVM Windows client

Native Windows 10/11 x64 JetKVM client, planned in C# / .NET 10. This repository is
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

The unmodified Go engine builds for Windows x64 with cgo disabled. This proves
compilation only. No Windows app, IPC harness, decoder or input implementation
exists yet, and no emulator or real-device connection has been tested.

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

The app build/output-copy scripts, .NET projects and FFmpeg native ABI selection
are tracked in [issue #4](https://github.com/alexkibler/BlitzKVM-Windows/issues/4).
They are not available yet. FFmpeg DLL download and build/run instructions must be
completed there once FFmpeg.AutoGen is pinned; arbitrary DLL versions cannot be mixed.

## Development safety

Develop against the emulator at `http://127.0.0.1:8080`, not a real JetKVM attached
to the workstation running this client. Never send input before the engine reports
`connected`. Real-device input/settings/reboot must never target this workstation.
No real device was contacted during initial setup.

## Licenses

The upstream [MIT license](LICENSE) and notices are preserved. New Windows-specific
work uses [windows/LICENSE](windows/LICENSE). See [THIRD_PARTY_NOTICES](THIRD_PARTY_NOTICES).
