# Nexus: notes for Claude Code

Nexus is a Windows tray utility that turns Apollo (a Sunshine fork with the SudoVDA virtual display driver) into a console-like streaming host: when a Moonlight/Artemis client streams, Windows switches to the virtual display and streaming audio; when the session ends, the desktop returns exactly to how it was.

**Read first:** `docs/SPEC-phase1.md` is the build spec and wins over everything else. `docs/DESIGN.md` is background. `CHANGELOG.md` records each task: what changed, what to test on the host, and deviations from the spec.

## Commands

Run from the repo root on the Windows host (Windows 11, .NET 10 SDK):

```powershell
dotnet build Nexus.slnx -c Release      # must stay at 0 warnings (warnings are errors)
dotnet test Nexus.slnx -c Release       # 40 tests, all passing as of 2026-12-06
```

Outputs land in `src\<Project>\bin\Release\<tfm>\` (no `x64` folder in the path).

## Layout

| Project | TFM | What it is |
| --- | --- | --- |
| `src/Nexus.Core` | `net10.0` | Contracts (`Contracts.cs`), `SessionOrchestrator`, `DesktopComparer`, `BaselineTracker`, `PipeProtocol`, logging. No Win32, so tests run anywhere. |
| `src/Nexus.Native` | windows | `TopologyReader` (DisplayConfig + HDR + power plan), `AudioReader` (Core Audio COM), dry-run controllers. Interop in `Interop/`. |
| `src/Nexus.Persistence` | `net10.0` | `SqliteStateStore`: `baseline`, `session`, `event_log`, `settings`; WAL; schema via `PRAGMA user_version`. |
| `src/Nexus.Agent` | windows, WinForms | `nexus-agent.exe` tray app: `AgentHost` wiring, `PipeServer` (ACL: user + SYSTEM), `BaselineMonitor`, `TrayContext`, `AutoStart` (HKCU Run). |
| `src/Nexus.Hook` | windows | `nexus-hook.exe`: `probe do|undo` (Task 0 logging, always exit 0) and `agent status|restore|signal|console` (manual pipe client). |
| `src/Nexus.Probe` | windows | `nexus-probe.exe`: Task 0 display/audio change monitor with typed scenario markers. |
| `tests/Nexus.Core.Tests` | `net10.0` | xUnit. `Fakes.cs` has `Rig` (fake desktop, controllers, in-memory store, `FakeDelay` that holds only grace waits). |
| `tools/summarise-probe.py` | Python 3 | Merges probe logs into a Markdown timeline per scenario. |

Runtime data: agent DB and logs in `%LOCALAPPDATA%\Nexus\`; probe logs in `%ProgramData%\Nexus\probe\`.

## Status (2026-12-06)

| Task | State |
| --- | --- |
| Task 0: probe tools | Code done and builds. **The seven Apollo scenarios have not been run yet**: follow `docs/spikes/apollo-probe-setup.md`, then write `docs/spikes/0.1-apollo-session.md` with the decision. |
| Milestone 1.1: core, persistence, agent | Done: builds clean, 40/40 tests pass. Manual tray checks in `CHANGELOG.md` not yet run on the host. |
| Milestone 1.2: display, audio, power engine | **Next.** Not started. |
| Milestones 1.3, 1.4 | Not started. 1.3 depends on the Task 0 result. |

## Next: Milestone 1.2

Replace the dry-run controllers with real ones in `Nexus.Native`, behind the existing `IDisplayController`, `IAudioController` and `IPowerController` interfaces (`src/Nexus.Core/Contracts.cs`). Spec section "Milestone 1.2" has the full list. In short:

- `DisplayController`: isolate (wait for virtual display, make it primary, deactivate physical displays in one `SetDisplayConfig`), restore the saved topology in one call, then HDR per display via `DisplayConfigSetDeviceInfo` (`SET_ADVANCED_COLOR_STATE`), then the safety net (`SDC_TOPOLOGY_EXTEND`, then `SDC_TOPOLOGY_INTERNAL`). Restoring needs the full path/mode arrays, so extend the snapshot (or store the raw `QueryDisplayConfig` arrays alongside `TopologySnapshot`) rather than rebuilding paths from `DisplayInfo` alone.
- `AudioController`: `IPolicyConfig` (undocumented COM; keep it in one file) to set defaults for all three roles; find the streaming device by friendly name from settings.
- `PowerController`: `PowerSetActiveScheme`; High Performance GUID `8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c`, prefer Ultimate Performance if present.
- `nexus-agent debug isolate` / `debug restore` for manual testing; `docs/testing/manual-1.2.md`.
- Switch `AgentHost` to the real controllers when `NexusSettings.DryRun` is false. Keep dry-run the default until the manual 1.2 tests pass on the host.

## Rules that matter

1. Never leave a code path that can end with no active physical display. Every restore path ends in the safety net. Test isolate/restore with `Win+P` and `Win+Ctrl+Shift+B` in mind as manual escape hatches.
2. The session row and dirty flag are written before the first desktop change (see `StartSessionAsync`). Keep it that way.
3. Never save a virtual display into the baseline (`BaselineTracker` enforces it; `DesktopComparer` ignores virtual displays).
4. Apollo-specific details (env var names, log patterns, pairing endpoint) live in one class each, behind an interface.
5. Commit straight to `main` in small, building commits; no PRs. Add a `CHANGELOG.md` entry per task with "what to test on the host".
6. Unknown Apollo/SudoVDA/Windows behaviour: add a probe or log line and note it in `CHANGELOG.md`. Don't guess.
7. No Session 0 Windows Service in Phase 1; nothing from Phase 2 or later.

## Gotchas found so far

- `IsVirtual` is a heuristic (indirect output technology 16/17, or "SudoVDA"/"SudoMaker" in the device path) until Task 0 confirms SudoVDA's real identifiers.
- Grace timer: take `CancellationToken` values before starting background tasks; a reconnect can dispose the source first (fixed in `f8b3352`).
- Package versions float (`10.0.*`, `17.*`, `2.9.*`, `3.1.*`) because the first code was written without NuGet access. Pin them to what `obj/project.assets.json` resolved.
- `Directory.Build.props` sets warnings as errors but excludes NuGet advisory codes (NU190x, NU1603, NU1701).
- In Sunshine-derived hosts, Disconnect may not run UNDO (only Quit App does). That is exactly what Task 0 checks; Milestone 1.3's signal source depends on it.
