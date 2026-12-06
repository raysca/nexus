# Project Nexus: Phase 1 Build Spec

As of 6 December 2026.

## Purpose and scope

Build Phase 1 of Project Nexus ("One-Click Console Mode"): when a Moonlight or Artemis client starts streaming from Apollo, Windows switches to the virtual display and streaming audio, and when the session ends, Windows returns to exactly the desktop it had before. Task 0 is a short probe of Apollo's session behaviour, and its result decides how Nexus detects a disconnect.

This spec is written for a coding agent. Work through the tasks in order, committing straight to `main` (no pull requests), and stop at the end of Milestone 1.4. The design document `docs/DESIGN.md` (*Project Nexus - MVP Architecture & Roadmap*) gives the background; where the two disagree, this spec wins.

**In scope:** Task 0 (session probe), Milestones 1.1 to 1.4.

**Out of scope for this spec:** game discovery and apps.json sync (Phase 2), nexus-launch.exe, per-client profiles and disconnect policies (Phase 3), the rule builder and installer (Phase 4), the Session 0 Windows Service.

## Key decisions

1. **No Session 0 service in Phase 1.** The service cannot change displays or audio, and nothing in Phase 1 needs LocalSystem rights. All session logic runs in the User Agent, a tray app started at user logon. Revisit the service in Phase 2 if apps.json writes need elevation.
2. **Session logic never depends on Apollo directly.** The orchestrator consumes `SessionSignal` events (`SessionStarted`, `ClientDisconnected`, `ClientReconnected`, `SessionEnded`) from an `ISessionSignalSource`. Hook-based and log-based sources plug in behind that interface, so the Task 0 result changes one class, not the state machine.
3. **Apollo calls Nexus through a small CLI, `nexus-hook.exe`.** It is registered as Apollo's global DO and UNDO prep command, forwards the call and the environment over a named pipe to the User Agent, and exits quickly. It never changes displays or audio itself.
4. **Restore is driven by persisted state, not memory.** The pre-session snapshot and a dirty flag are written to SQLite before any change to the desktop, so a crash, reboot or power loss can always be recovered at the next logon or resume.
5. **At least one physical monitor is always recoverable.** Every restore path ends with the physical monitor safety net, and a global emergency hotkey triggers a restore even when the Control Center is not visible.

## Task 0: Apollo session probe

Goal: find out exactly what Apollo does at each session event, so Milestone 1.3 uses a disconnect signal that actually exists. Build the tools first; the person running the project runs the scenarios on a real Windows host with Apollo installed and returns the logs.

**Build:**

- `nexus-hook.exe` in probe mode (`nexus-hook probe do` / `nexus-hook probe undo`): appends one JSON line per call to `%LOCALAPPDATA%\Nexus\probe\hooks.jsonl` with UTC timestamp (ms), the verb, process ID, parent process name, user name, session ID, integrity level, and every environment variable whose name starts with `APOLLO_` or `SUNSHINE_`. It must exit within 200 ms and always return exit code 0, because a failing prep command aborts the stream.
- `nexus-probe.exe`, a console monitor that writes `topology.jsonl` and `audio.jsonl` in the same folder: a full snapshot (see Data model) on start, then a new line on every `WM_DISPLAYCHANGE`, every `IMMNotificationClient` callback, and once a second while anything changed in the last 10 seconds.
- `docs/spikes/apollo-probe-setup.md`: how to register the hook in Apollo's global prep commands (DO and UNDO, not elevated) and start the monitor.
- A script `tools/summarise-probe.py` that merges the three logs into one timeline per scenario.

**Scenarios the person will run** (each from a fresh connect, noted in the setup doc):

| # | Scenario |
| --- | --- |
| 1 | Connect, then Quit App from the client |
| 2 | Connect, then Disconnect without quitting |
| 3 | Connect, Disconnect, reconnect within 30 s |
| 4 | Connect, then force-close the client app |
| 5 | Connect, then drop the client off the network |
| 6 | Connect, then sleep the host |
| 7 | Connect, then kill the Apollo process |

**Deliverable:** `docs/spikes/0.1-apollo-session.md` with, per scenario, whether DO and UNDO fired, the delay from the user action, when SudoVDA appeared and detached, and which client variables were present. It ends with a decision:

- UNDO fires on disconnect within 5 s in scenarios 2, 4 and 5 → implement `HookSignalSource` only.
- Otherwise → implement `HookSignalSource` for start and end, plus a second source that detects disconnect and reconnect (tailing Apollo's log is the expected route; the agent proposes the exact patterns from the captured logs).

Until the result arrives, continue with Milestones 1.1 and 1.2, which do not depend on it.

## Solution layout and stack

One solution, `Nexus.sln`, targeting .NET 10 (`net10.0-windows10.0.19041.0`), x64, nullable enabled, warnings as errors. Windows 11 23H2 or later is the supported host.

| Project | Type | Responsibility |
| --- | --- | --- |
| `Nexus.Core` | Class library | Contracts, models, `SessionOrchestrator` state machine, `ISessionSignalSource`, `IDisplayController`, `IAudioController`, `IPowerController`, `IStateStore`. No Win32 calls. |
| `Nexus.Native` | Class library | DisplayConfig, HDR (`DisplayConfigSetDeviceInfo`), Core Audio and `IPolicyConfig` interop, power plan switching. Implements the Core interfaces. |
| `Nexus.Persistence` | Class library | SQLite store (`Microsoft.Data.Sqlite`), schema migrations, `IStateStore`. |
| `Nexus.Agent` | WinExe, tray | User Agent: hosts the orchestrator, signal sources, baseline monitor, pipe server, emergency hotkey, tray icon. |
| `Nexus.Hook` | Console | `nexus-hook.exe`: probe mode (Task 0) and `do` / `undo` forwarding to the agent. |
| `Nexus.Probe` | Console | `nexus-probe.exe` monitor for Task 0. |
| `Nexus.ControlCenter` | WinUI 3 app | Status window, Console Mode toggle, Restore Desktop Now, pairing screen. |
| `Nexus.Core.Tests` | xUnit | State machine and restore logic against fakes. |
| `Nexus.Native.Tests` | xUnit | Snapshot serialisation, virtual-display filtering against recorded topologies. |

Library choices:

- Interop: `Microsoft.Windows.CsWin32` source generator; hand-written COM definitions only for `IPolicyConfig`, isolated in one file.
- Tray icon: `H.NotifyIcon` or a plain `NotifyIcon` on a hidden window; no WinUI in the agent process.
- Windows App SDK: pin the exact current stable 2.x release in `Directory.Packages.props`.
- Logging: `Microsoft.Extensions.Logging` with a rolling JSON-lines file sink under `%LOCALAPPDATA%\Nexus\logs`.
- IPC: `System.IO.Pipes`, pipe name `nexus-agent-<user SID>`, ACL limited to the current user and SYSTEM, length-prefixed JSON messages.
- Startup: the agent registers itself in `HKCU\...\Run`; a single-instance mutex prevents duplicates.

## Session state machine and data model

`SessionOrchestrator` owns one session at a time and persists its state on every transition, before acting. States: `Idle`, `Preparing`, `Streaming`, `GracePeriod`, `Restoring`, `Verifying`, `Dirty`, `Failed`.

| From | Event | To | Action |
| --- | --- | --- | --- |
| Idle | `SessionStarted` | Preparing | Freeze baseline into the session row, set dirty = true, then isolate (Milestone 1.2) |
| Preparing | Isolation done | Streaming | Record applied topology and audio |
| Preparing | Isolation failed or 20 s timeout | Restoring | Log the failure, restore immediately |
| Streaming | `ClientDisconnected` | GracePeriod | Start grace timer (default 20 s, configurable 0 to 120 s) |
| GracePeriod | `ClientReconnected` | Streaming | Cancel timer; re-check that isolation still holds |
| GracePeriod | Timer expires | Restoring | Wait for SudoVDA to detach (max 10 s), then restore |
| Streaming or GracePeriod | `SessionEnded` | Restoring | Same as timer expiry, no grace wait |
| Any | Manual restore (hotkey, tray, Control Center) | Restoring | Skip grace and detach wait |
| Restoring | Restore applied | Verifying | Run verification passes |
| Verifying | Display and audio match baseline | Idle | Clear dirty flag, close session row |
| Verifying | Still wrong after 3 passes | Failed | Apply safety net, notify via tray, keep dirty = true |
| Agent start, logon or resume with dirty = true | (on load) | Dirty | Then Restoring, unless a live Apollo session is detected |

A `SessionStarted` while not `Idle` is logged and ignored, except in `GracePeriod`, where it counts as `ClientReconnected`. Every event and transition is written to the `event_log` table and the log file.

**Snapshot** (used for baseline, pre-session state and verification):

- `displays[]`: adapter LUID, target ID, monitor device path, friendly name, `isVirtual`, active, primary, position, resolution, refresh rate (numerator and denominator), rotation, scaling, HDR enabled.
- `audio`: default render device ID for each role (Console, Multimedia, Communications), plus the default capture device ID for each role.
- `powerPlan`: active scheme GUID.
- `capturedAt` (UTC) and `windowsBuild`.

A display is virtual when its monitor device path or adapter matches the SudoVDA hardware ID (confirm the exact ID in Task 0). Virtual displays are never written into a baseline.

**SQLite tables** (`%LOCALAPPDATA%\Nexus\nexus.db`, WAL mode):

| Table | Key columns |
| --- | --- |
| `baseline` | `id` (always 1), `snapshot_json`, `updated_at` |
| `session` | `id`, `state`, `client_name`, `client_id`, `started_at`, `ended_at`, `pre_session_json`, `dirty`, `failure_reason` |
| `event_log` | `id`, `session_id`, `at`, `kind`, `detail_json` |
| `settings` | `key`, `value` |

## Milestones

### Milestone 1.1: Core, persistence and agent host

Build `Nexus.Core`, `Nexus.Persistence` and the `Nexus.Agent` shell: the state machine with fake controllers, the SQLite store, the pipe server, the tray icon, single-instance start at logon, and logging.

The baseline monitor runs in the agent: while the state is `Idle`, it re-captures the snapshot 2 s after the last `WM_DISPLAYCHANGE` or audio default-device change (debounced) and saves it if it differs and contains at least one active physical display. It stops updating the moment the state leaves `Idle`.

Acceptance criteria:

- [ ] Every transition in the state table is covered by a unit test using fake controllers and a fake clock, including grace-period reconnect and timeout.
- [ ] Killing the agent mid-`Streaming` and restarting it moves the session to `Dirty`, then `Restoring` (verified with fakes).
- [ ] A baseline is never saved while a virtual display is active or while the state is not `Idle` (tested with recorded topologies).
- [ ] A second agent instance exits immediately; the pipe rejects connections from another user.
- [ ] Agent idle working set measured and logged at startup; target under 40 MB.

### Milestone 1.2: Display, audio and power engine

Implement `Nexus.Native`:

- **Isolate:** wait until the virtual display is active (poll every 250 ms, max 10 s), set it as primary, deactivate all physical displays in one `SetDisplayConfig` call, set all three render roles to the streaming endpoint (the Apollo or Steam Streaming Speakers device; make the device name a setting), and switch to the High Performance plan (or Ultimate Performance if present).
- **Restore:** re-apply the frozen pre-session topology in one `SetDisplayConfig` call using the saved paths and modes, then HDR per display, then primary, then all six audio role defaults, then the power plan.
- **Verify:** 1 s after restore, re-capture and compare against the target. On a mismatch, re-apply only what differs. Up to 3 passes, 1 s apart.
- **Safety net:** if no physical display is active after the last pass, call `SetDisplayConfig` with `SDC_TOPOLOGY_EXTEND | SDC_APPLY`; if that fails, `SDC_TOPOLOGY_INTERNAL`. Log which step recovered the display.
- Wrap `IPolicyConfig` behind `IAudioController`; if the COM call fails, log it and surface the error in the tray instead of retrying forever.

Acceptance criteria:

- [ ] A `nexus-agent debug isolate` / `debug restore` command runs each half by hand, for manual testing on real hardware.
- [ ] Restore returns a two-monitor, one-HDR desktop to its exact layout, primary and HDR state (manual test, documented in `docs/testing/manual-1.2.md`).
- [ ] Audio for all three roles ends on the baseline device even when Windows switches to Steam Streaming Speakers after restore (manual test).
- [ ] Snapshot capture and comparison are unit-tested against recorded topology JSON from at least three setups.

### Milestone 1.3: Apollo integration and recovery

Implement `nexus-hook do` / `undo` and the signal source(s) chosen in Task 0. `nexus-hook` sends `{verb, env, timestamp}` to the agent and exits with code 0 within 500 ms, even if the agent is not running (log the miss to the hook's own file).

Recovery:

- On agent start, user logon (`WTS_SESSION_LOGON`, `WTS_SESSION_UNLOCK`) and resume (`PBT_APMRESUMEAUTOMATIC`), if a session row has dirty = true and Apollo reports no active session, restore it.
- Emergency hotkey `Ctrl+Alt+Shift+R` (configurable) triggers a manual restore from any state.

Acceptance criteria:

- [ ] Real end-to-end run on the host: connect from Moonlight, physical monitors go to standby and audio moves; end the session, desktop and audio return within grace + 15 s.
- [ ] Disconnect then reconnect inside the grace window keeps the session isolated with no flicker of the physical monitors.
- [ ] Pulling the host's power mid-stream, then booting and logging in, restores the desktop without user action.
- [ ] The hotkey restores the desktop from `Streaming`, `GracePeriod` and `Failed`.

### Milestone 1.4: Control Center and tray

Tray menu: status line, Console Mode on/off, Restore Desktop Now, Open Control Center, Open logs folder, Exit.

`Nexus.ControlCenter` (WinUI 3, launched on demand, talks to the agent over the pipe):

- **Status:** current state, client name, session start time, last restore result with the verification outcome.
- **Console Mode toggle:** when off, the agent ignores session signals (Apollo still streams, Nexus does nothing).
- **Restore Desktop Now** button.
- **Pairing:** a PIN field and client name that submit to Apollo's local pairing endpoint on `https://127.0.0.1:47990`, plus the list of paired clients with Unpair. Apollo web UI credentials are entered once and stored with DPAPI (current user).
- **Settings:** grace period, streaming audio device name, emergency hotkey.
- **Export diagnostics:** zips the logs, the last 20 sessions from `event_log` and current snapshots to the desktop.

Acceptance criteria:

- [ ] Pairing a new Moonlight client works end to end from the Control Center without opening Apollo's web UI.
- [ ] Closing the Control Center leaves the agent running; the Control Center process does not stay resident.
- [ ] Console Mode off: connecting a client changes nothing on the host.

## Testing, definition of done and agent rules

**Testing.** Display and audio changes cannot run in CI, so all session logic is tested in `Nexus.Core.Tests` against fake controllers, a fake signal source and a fake clock. Native code is tested on recorded snapshot JSON. Each milestone that touches hardware adds a manual test script under `docs/testing/` with numbered steps and expected results, for the person to run on the host.

**Logging.** Every component logs JSON lines with a `sessionId` where one exists. Each session produces a readable timeline: signal received, state changes, snapshot before and after, each verification pass and its differences, and the final result.

**Definition of done for each task:**

- Builds with zero warnings; all unit tests pass in `dotnet test`.
- Acceptance criteria met, or the ones needing real hardware written up as a manual test script.
- `README.md` and `docs/` updated for anything a user or the next task needs.
- Small commits pushed straight to `main`, so each one can be pulled and tested on the host right away. At the end of each task, add a short entry to `CHANGELOG.md`: what changed, what to test on the host, and what was not done and why.

**Rules for the agent:**

1. Never ship a code path that can leave the host with no active physical display and no way back. Every restore path ends in the safety net.
2. Write the session row and dirty flag before the first change to the desktop, never after.
3. Never write a virtual display into the baseline.
4. Keep Apollo-specific details (environment variable names, log patterns, pairing endpoint) in one class each, behind an interface.
5. Do not build anything from Phase 2 or later, and do not add the Windows Service.
6. Keep `main` building at every push. Something half-finished goes behind a setting that is off by default, not on a branch.
7. When a fact about Apollo, SudoVDA or Windows behaviour is unknown, add a probe or a log line and a note in `CHANGELOG.md`; do not guess.
