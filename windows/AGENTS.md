# Windows client work

- Track all planned, active and completed work in the fork's issues:
  https://github.com/alexkibler/BlitzKVM-Windows/issues/1. Update acceptance
  checklists with actual commands/results and reference issues in small commits.
- Work and push on `windows-client` in this fork; do not open issues or PRs upstream.
- Read `../docs/PLAN.md`, `../README_WINDOWS.md` and `../handoff.md`. Preserve the
  pinned, unmodified engine submodule. Do not build the duplicate root Go sources
  for the Windows client.
- Never send input/settings/reboot to a real JetKVM attached to the workstation
  running the client. Use the emulator for reproducible mutation tests. Real
  targets require a confirmed separate computer and session authorization.
- Never commit credentials, actual device addresses/IDs, private environment data,
  screenshots of a real target, SDK downloads or generated artifacts. Use generic
  placeholders in source, docs and GitHub issues.
- Use .NET 10. Keep Core platform-neutral and run its xUnit suite on Windows and
  Linux when changing behavior. Verify native video and input in the Windows app;
  a build alone does not prove smooth playback or safe capture/release.
- Keep input behind the connected/control gate, discard stale input and snapshots
  across session changes, and release all remote keys/buttons on capture loss.
- Test trust and credential changes against an attacker/incorrect-device case.
  Preserve TLS and device pins when changing addresses; never silently clear them.
- Shell scripts use LF. Build tools: `../scripts/build-engine.ps1`,
  `../scripts/build-engine.sh`, `../scripts/prepare-native.ps1` and
  `../scripts/build-windows.ps1`. Native dependency ABIs/hashes are pinned.
