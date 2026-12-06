# Changelog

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
- This code was written without a Windows build environment and has not been compiled yet.
