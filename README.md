# Nexus

A Windows host utility that turns Apollo into a console-like game streaming host: when a Moonlight or Artemis client connects, Windows switches to the virtual display and streaming audio, and when the session ends it returns to exactly the desktop it had before.

## Docs

- [`docs/SPEC-phase1.md`](docs/SPEC-phase1.md): the Phase 1 build spec. Start here.
- [`docs/DESIGN.md`](docs/DESIGN.md): the full architecture and roadmap.

## Build

Needs Windows 11, the .NET 10 SDK and (for the Control Center, later) Visual Studio 2026 with the WinUI workload.

```powershell
dotnet build Nexus.slnx -c Release
dotnet test Nexus.slnx -c Release
```

## Status

Task 0 (Apollo probe tools) and Milestone 1.1 (state machine, SQLite store, tray agent in dry-run mode) are done; Milestone 1.2 is next. `CLAUDE.md` has the full handoff notes; see `docs/spikes/apollo-probe-setup.md` to run the probe. Work happens directly on `main`; `CHANGELOG.md` says what to test after each task.
