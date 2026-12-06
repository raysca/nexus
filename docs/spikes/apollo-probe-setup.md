# Task 0: Apollo probe setup

This records exactly what Apollo does at each session event: when it runs the DO and UNDO prep commands, what environment it passes them, and when the SudoVDA virtual display and the streaming audio device appear and disappear. The result decides how Nexus detects a disconnect (see `docs/SPEC-phase1.md`, Task 0).

You need: the Windows host with Apollo installed and a Moonlight or Artemis client already paired, plus the .NET 10 SDK and Python 3.

## 1. Build the tools

From the repo folder in a terminal (not elevated):

```powershell
dotnet publish src\Nexus.Hook  -c Release -o C:\Nexus\tools
dotnet publish src\Nexus.Probe -c Release -o C:\Nexus\tools
```

This puts `nexus-hook.exe` and `nexus-probe.exe` in `C:\Nexus\tools`. Check the hook works:

```powershell
C:\Nexus\tools\nexus-hook.exe probe do
Get-Content C:\ProgramData\Nexus\probe\hooks.jsonl -Tail 1
```

You should see one JSON line with `"verb":"do"`. Delete that test line's file before the real run, or start the monitor with `--fresh` (step 3), which archives old logs.

## 2. Register the hook in Apollo

1. Open Apollo's web UI (`https://localhost:47990`) and go to **Configuration → General → Command Preparations** (the global prep commands, not a per-app setting).
2. Add one entry:
   - **Do:** `C:\Nexus\tools\nexus-hook.exe probe do`
   - **Undo:** `C:\Nexus\tools\nexus-hook.exe probe undo`
   - **Run as administrator:** off.
3. Save and let Apollo restart.

The hook always exits with code 0 within about 200 ms, so it cannot block or abort a stream.

## 3. Start the monitor

In a second terminal (not elevated):

```powershell
C:\Nexus\tools\nexus-probe.exe --fresh
```

It prints the current displays and audio outputs, then a new line every time either changes. Leave it running for all the scenarios.

All logs go to `C:\ProgramData\Nexus\probe\`: `hooks.jsonl`, `topology.jsonl`, `audio.jsonl` and `markers.jsonl`.

## 4. Run the scenarios

Before each scenario, type its number in the monitor window and press Enter. That writes a marker, so the report can split the timeline. Start each one from a state with no active stream, and wait about 30 seconds after the last step before typing the next number.

| # | Scenario | Steps |
| --- | --- | --- |
| 1 | Quit App | Connect from the client and launch Desktop. Wait 15 s. Use the client's **Quit App** / **Quit Session**. |
| 2 | Disconnect | Connect and launch Desktop. Wait 15 s. **Disconnect** from the client without quitting. Wait 60 s. Then connect again and Quit App, to clean up. |
| 3 | Reconnect | Connect, wait 15 s, Disconnect, then reconnect within 30 s. Wait 15 s, then Quit App. |
| 4 | Client force-close | Connect, wait 15 s, then force-close the Moonlight/Artemis app on the client (swipe it away or kill it). Wait 60 s. |
| 5 | Network drop | Connect, wait 15 s, then turn off Wi-Fi on the client (or unplug it). Wait 60 s, then reconnect the network. |
| 6 | Host sleep | Connect, wait 15 s, then put the host to sleep (Start → Power → Sleep). Wake it after 30 s and sign in. |
| 7 | Apollo killed | Connect, wait 15 s, then on the host run `Stop-Process -Name sunshine -Force` (or end Apollo's process in Task Manager). Restart Apollo afterwards. |

If any scenario leaves the host on the virtual display with the physical monitors off, press **Win+P** and then Enter, or **Win+Ctrl+Shift+B**, to get the screen back. Write down anything odd you notice.

Type `q` and Enter in the monitor to stop it.

## 5. Produce the report

```powershell
python tools\summarise-probe.py > probe-report.md
```

To have the logs read directly, copy them into the repo's ignored `probe-logs` folder:

```powershell
New-Item -ItemType Directory -Force probe-logs | Out-Null
Copy-Item C:\ProgramData\Nexus\probe\*.jsonl probe-logs\
```

The findings and the decision go in `docs/spikes/0.1-apollo-session.md`.

## What to look for

- Whether **UNDO** fires in scenarios 2, 4 and 5, and how long after the action.
- Whether **DO** fires again on the reconnect in scenario 3.
- The `APOLLO_*` / `SUNSHINE_*` variables in each hook call, especially any client name or ID.
- The hook's `user` and `integrity`: whether Apollo runs prep commands as you or as SYSTEM.
- When SudoVDA appears relative to DO (before or after), and when it disappears relative to UNDO.
- The SudoVDA display's `monitorDevicePath`, `adapterDevicePath` and `outputTechnology`, which decide how Nexus recognises a virtual display.
