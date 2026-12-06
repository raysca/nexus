# Changelog

## Milestone 1.1: Core, persistence and agent host (2026-12-06)

**What changed**

- `SessionOrchestrator` (Nexus.Core): the full state table from the spec. The session row and dirty flag are written before any desktop change; every transition is persisted and logged to `event_log`. Grace timer, reconnect handling, detach wait, 3-pass verification with targeted re-apply, safety net, manual restore from any state, and crash recovery (`RecoverAsync`).
- `DesktopComparer`: compares a target desktop with the current one (physical displays, primary, position, resolution, refresh, HDR, all six audio roles, power plan). Virtual displays are ignored.
- `BaselineTracker`: saves the idle baseline only while idle, only with a physical display and no virtual display, and only when it changed.
- `SqliteStateStore` (Nexus.Persistence): `baseline`, `session`, `event_log` and `settings` tables in `%LOCALAPPDATA%\Nexus\nexus.db`, WAL mode, schema versioned with `user_version`.
- `nexus-agent.exe` (Nexus.Agent): tray app with status, Console Mode, Restore Desktop Now, Open logs folder and Exit. Single instance per user session, starts at logon (HKCU Run key, skip with `--no-autostart`), JSON-lines logs in `%LOCALAPPDATA%\Nexus\logs`, logs its working set at start and after 30 s.
- Pipe server: `nexus-agent-<user SID>`, ACL limited to the signed-in user and SYSTEM, length-prefixed JSON (`PipeProtocol` in Core).
- `nexus-hook agent status | restore | signal <started|disconnected|reconnected|ended> [client] | console <on|off>`: drives the agent by hand for testing.
- `tests/Nexus.Core.Tests`: 22 orchestrator tests covering every transition (including kill-and-restart recovery), plus comparer, baseline, SQLite and pipe protocol tests.

**What to test on the host**

1. `dotnet build Nexus.slnx -c Release` and `dotnet test Nexus.slnx -c Release`.
2. Run `src\Nexus.Agent\bin\Release\net10.0-windows10.0.19041.0\nexus-agent.exe`. A tray icon appears; its menu shows "Nexus: Idle (dry run)".
3. In a terminal: `nexus-hook agent status`, then `nexus-hook agent signal started Deck`, `nexus-hook agent signal disconnected`, wait 20 s, `nexus-hook agent status` (should be back to Idle). Nothing on screen should change: the agent is in dry-run mode.
4. Open the logs folder from the tray and check the session timeline in today's `nexus-*.jsonl`.
5. Start a second copy of `nexus-agent.exe`: it should exit at once.

**Not done, and why**

- The agent always runs in dry-run mode: it reads the real desktop but only logs the display, audio and power changes it would make. The real engine is Milestone 1.2.
- The baseline monitor listens to `SystemEvents.DisplaySettingsChanged` and polls audio defaults every 5 s instead of registering an `IMMNotificationClient`; the result is the same debounced capture.
- Apollo session detection for recovery (`apolloSessionActive`) is hard-coded to false until Milestone 1.3.
- Test package versions float (`17.*`, `2.9.*`, `3.1.*`, `10.0.*`) because this code was written without NuGet access; pin them once the first restore succeeds.
- Built on the host with 0 warnings. The first test run found a real race in the grace timer (it read its cancellation token after a reconnect could already have disposed the source); fixed.

## Task 0: Apollo probe tools (2026-12-06)

**What changed**

- Solution skeleton: `Nexus.slnx`, `Directory.Build.props` (.NET 10, x64, nullable, warnings as errors).
- `Nexus.Core`: snapshot models (`DisplayInfo`, `TopologySnapshot`, `AudioEndpoint`, `AudioSnapshot`). Targets plain `net10.0` so its tests can run anywhere.
- `Nexus.Native`: `TopologyReader` (DisplayConfig paths, monitor and adapter names, HDR state, power plan) and `AudioReader` (default render and capture endpoint for each role). These are the start of the Milestone 1.2 engine.
- `nexus-hook.exe probe do|undo`: logs each Apollo prep-command call with its user, integrity level, parent process and `APOLLO_*` / `SUNSHINE_*` variables. Always exits 0.
- `nexus-probe.exe`: logs every display and audio change while scenarios run, with typed scenario markers.
- `tools/summarise-probe.py`: merges the logs into a Markdown timeline per scenario.
- `docs/spikes/apollo-probe-setup.md`: build, Apollo registration and scenario steps.

**What to test on the host**

1. `dotnet build Nexus.slnx -c Release` builds with no errors or warnings.
2. Follow `docs/spikes/apollo-probe-setup.md` and run the seven scenarios.

**Not done, and why**

- Logs go to `%ProgramData%\Nexus\probe`, not `%LOCALAPPDATA%` as the spec says: if Apollo runs prep commands as SYSTEM, LocalAppData would point at the system profile and the logs would be lost.
- `nexus-probe` polls every 250 ms instead of listening for `WM_DISPLAYCHANGE` and `IMMNotificationClient`. That is accurate enough for the timeline and avoids a message loop and COM callbacks in a throwaway tool; the User Agent will use the events.
- The solution file is `Nexus.slnx` (the XML format that .NET 10 and Visual Studio 2026 use by default) rather than `Nexus.sln`.
- Virtual-display detection (`IsVirtual`) is a guess based on the indirect output technology that IddCx drivers report, plus "SudoVDA"/"SudoMaker" in the device path. Task 0 confirms the real identifiers.
- Built on the host with 0 warnings and 0 errors.
