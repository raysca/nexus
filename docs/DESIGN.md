# Project Nexus: Native Windows Session Orchestration & Console Layer for Apollo

> Copy of the Google Doc *Project Nexus - MVP Architecture & Roadmap* as of 6 December 2026. For Phase 1 implementation, `docs/SPEC-phase1.md` takes precedence where the two differ.

## 1. Product Vision & Scope

**Nexus** is a native Windows host utility that turns **Apollo** (and its built-in SudoVDA virtual display driver) into a frictionless, console-like game streaming host—without building a custom streaming protocol or custom client.

- **Client Strategy:** Zero custom client development for v1. Users connect with standard **Moonlight** or **Artemis** clients on Steam Deck, handhelds, tablets, Apple TV, or laptops.
- **Host Strategy:** Bundle Apollo as a managed headless streaming engine. Nexus handles zero-config game auto-discovery, desktop topology isolation, multi-role audio routing, game lifecycle policies, and crash-proof desktop restoration.
- **Core Promise:** When a client connects, Windows cleanly prepares for streaming. When the client disconnects (or crashes/sleeps), Windows reliably returns to its exact prior desktop state.

## 2. System Architecture

Because Windows Services run in **Session 0** (isolated from desktop monitors, GPU display topologies, and user audio sessions), Nexus splits responsibilities across five cooperating components built on **.NET 10 (LTS)** and **Windows App SDK 2.4+ (WinUI 3)**:

1. **Apollo Host Engine (Bundled, Web UI restricted to 127.0.0.1)**
   - SudoVDA Virtual Display Driver (Client-matched resolution, refresh rate, and HDR)
   - Global DO/UNDO hooks and apps.json game grid
2. **Nexus Background Service (Windows Service - Session 0)**
   - SQLite state & snapshots
   - Game auto-discovery
   - Apollo apps.json sync
   - Crash/boot watchdog
3. **Nexus Game Shim (nexus-launch.exe)**
   - Fires storefront URIs
   - Tracks the active game process tree
4. **Nexus User Agent (Interactive User Session - System Tray)**
   - Continuous idle baseline monitor
   - DisplayConfig engine (physical monitor isolation & restore)
   - Core Audio 3-role switcher (Console / Multimedia / Communications)
   - Game disconnect policy executor (Suspend / Close / Leave)
   - Wake / logon reconciliation watchdog
5. **Nexus Control Center (WinUI 3 Native App - Launched on Demand)**
   - Console Mode toggle & live session diagnostics
   - Auto-discovered game library & per-game disconnect policies
   - Per-client device profiles (TV, Handheld, Tablet)
   - Visual Trigger -> Condition -> Action rule builder

### Technology Stack

- **Runtime & Language:** C# / .NET 10 (LTS) — Native Windows P/Invoke performance, hosted background services, long-term support.
- **UI Framework:** WinUI 3 (Windows App SDK 2.4+, pinned to an exact stable release) — Modern native Windows 11 Fluent UI; launched on demand to keep idle RAM under 40 MB.
- **IPC:** Named Pipes (System.IO.Pipes) — Secured via Windows SID ACLs between LocalSystem Service and interactive user.
- **Persistence:** SQLite (Microsoft.Data.Sqlite) — Transactional session snapshots, idle baseline storage, game catalog, and rules.
- **Display API:** Win32 DisplayConfig (QueryDisplayConfig / SetDisplayConfig) — Atomic monitor enable/disable, primary assignment, and physical vs. virtual filtering.
- **Audio API:** Windows Core Audio (IMMDeviceEnumerator + IPolicyConfig) — Explicit switching and verification across all three Windows audio device roles.

## 3. Core Engineering Subsystems

### 3.1 Continuous Idle Baseline & Transactional Restoration

To prevent snapshot pollution (capturing temporary virtual monitors) and post-session drift (booting up the next day stuck on Steam Streaming Speakers or a black screen):

1. **Continuous Idle Baseline:** While no stream is active, the User Agent listens to WM_DISPLAYCHANGE and IMMNotificationClient events and continuously updates the saved **Idle Baseline** (physical monitors, primary display ID, resolution/Hz, HDR state, and all three default audio endpoints) in SQLite.
2. **Pre-Stream Isolation:** When Apollo's DO hook fires, the User Agent waits for SudoVDA to finish enumerating, disables physical desktop monitors so they enter standby, sets the virtual display as primary, routes audio (eConsole, eMultimedia, eCommunications), and switches the Windows power plan to High Performance.
3. **Grace Period & Teardown Sync:** On disconnect, Nexus waits a configurable grace window (e.g., 15–30 seconds) to ignore brief Wi-Fi dropouts. Once teardown is confirmed, it polls until SudoVDA detaches from the Windows display topology before restoring the Idle Baseline.
4. **3-Pass Verification & Wake Recovery:**
   - Re-queries audio endpoints and QueryDisplayConfig 1 second after restoration to catch and override Windows falling back to Steam Streaming Speakers (up to 3 retries).
   - Enforces a **Physical Monitor Safety Net** guaranteeing at least one physical monitor is active so the user can never be locked out on a black screen.
   - Hooks WM_POWERBROADCAST (PBT_APMRESUMEAUTOMATIC) and user logon to automatically reconcile any dirty session left behind by sleep, crash, or power loss.

### 3.2 Zero-Config Game Auto-Discovery & Launcher Shim

Users never browse for .exe files or edit Apollo's apps.json.

- **Multi-Storefront Scanner:** Automatically indexes installed titles via:
  - **Steam:** `libraryfolders.vdf` + `appmanifest_*.acf` -> `steam://rungameid/{AppID}`
  - **Xbox / Game Pass:** Windows PackageManager -> `shell:AppsFolder\{PFN}!{AppId}`
  - **Epic Games:** `ProgramData\Epic\EpicGamesLauncher\Data\Manifests\*.item` -> `com.epicgames.launcher://apps/...`
  - **GOG Galaxy:** Registry `HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\*`
- **Apollo Sync:** Writes discovered games and local/cached cover art directly into Apollo's apps.json and reloads Apollo's config so games appear immediately in Moonlight/Artemis.
- **Nexus Game Shim (nexus-launch.exe):** Bridges URI launches with Apollo's process lifecycle. It triggers Windows environment preparation first, launches the storefront URI, watches the game's install directory process tree (ignoring intermediate launchers like REDlauncher or EA App), and signals Apollo to end the stream when the main game exits cleanly.

### 3.3 Safe Game Disconnect Policies

Configurable per game or per client device when a stream ends without quitting the game:

- **Leave Running (Default):** Keeps the game open for quick resume.
- **Graceful Close:** Sends WM_CLOSE to the game window (with configurable timeout).
- **Process Suspend (Opt-in / Offline Only):** Uses NtSuspendProcess to freeze single-player offline titles and resume them on reconnect. Explicitly disabled/warned for titles protected by kernel anti-cheat (EAC, BattlEye, Vanguard).

### 3.4 Critical Risks to Validate Before Building

Each of these can invalidate part of Phase 1, so each has a matching spike in Phase 0.

- **Disconnect may not trigger UNDO:** In Sunshine-derived hosts, disconnecting from Moonlight pauses the session and leaves the app running. Undo commands run only on Quit App or app exit, and not at all if the host crashes. Sections 3.1 (Grace Period) and Milestone 1.3 assume UNDO fires on disconnect. If Apollo behaves the same way, Nexus needs its own disconnect signal (Apollo log or session state monitoring) to start the grace timer, and must treat UNDO as "session ended" rather than "client left".
- **Windows' saved display layouts:** Apollo gives each client a fixed virtual display identity, and Windows remembers the topology for each monitor combination, including "virtual display primary, physical monitors off". When SudoVDA detaches, Windows may apply its own remembered layout at the same moment Nexus restores the Idle Baseline. The restore sequence must wait for Windows to settle, then apply and verify.
- **Idle Baseline pollution:** If SudoVDA enumerates before the DO hook fires, the continuous baseline will record the virtual display. Filter virtual adapters by device path or adapter LUID, and freeze the baseline at the first sign of a session rather than when DO fires.
- **Undocumented audio API:** IPolicyConfig is an undocumented COM interface. Tools such as SoundSwitch and EarTrumpet rely on it, but a Windows feature update can change it. Keep it behind an interface, detect failure, and show a clear error instead of silently leaving audio on Steam Streaming Speakers.
- **HDR restore:** HDR (advanced colour) state is set per display through DisplayConfigSetDeviceInfo, separately from SetDisplayConfig topology changes. Restoration must apply and verify it as its own step.
- **Apollo licensing and maintenance:** Apollo is GPLv3. Bundling it in the Nexus installer requires shipping or linking its source and any patches. Apollo has a small maintainer base, so pin a tested version and keep the integration surface (hooks, apps.json, config reload) small enough to switch to upstream Sunshine if needed.

### 3.5 Architecture Corrections

- **Component count:** The architecture has five cooperating components: the bundled Apollo engine and four Nexus components (Background Service, Game Shim, User Agent, Control Center).
- **Session 0 service scope:** The service cannot touch displays or audio, and the User Agent already reconciles dirty state at logon. For v1, consider dropping the service and running privileged tasks (apps.json writes, Apollo config reload) through an elevated helper launched on demand. If the service stays, validate every pipe command from the user session, because a LocalSystem service that accepts commands from a user process is a privilege-escalation surface.
- **Single preparation trigger:** Both the Apollo DO hook and nexus-launch.exe trigger environment preparation. Give this to one owner (recommended: the DO hook) and limit the shim to launching and tracking the game.
- **Shim lifetime:** Make nexus-launch.exe the tracked "cmd" for each Apollo app and have it block until the game's process tree exits. Apollo then ends the session itself, with no API call or stored web UI credentials.
- **Tray host memory:** The 40 MB idle target matters most for the User Agent, which stays resident. Measure it early, and consider NativeAOT or a minimal tray host if a standard .NET 10 tray app exceeds it.
- **Visual rule builder:** Defer Milestones 4.1 and 4.2 until users ask for automation beyond per-client profiles and per-game policies. Keep the IAutomationAction abstraction internal until then.
- **Windows App SDK version:** The latest stable release at the time of writing is 2.4.0 (August 2026). Pin an exact stable version.

### 3.6 Missing Requirements

- **Client pairing:** With Apollo's web UI restricted to 127.0.0.1, users must enter the Moonlight PIN on the host. The Control Center needs a pairing screen in Phase 1, with a paired-client list and unpair.
- **Lock screen and secure desktop:** Define behaviour when the host is locked, when a UAC prompt appears on the secure desktop during a stream, and when a stream starts at the Windows sign-in screen.
- **Fast user switching:** Define which user session the User Agent acts on, and what happens when a different user is signed in.
- **Windows Update and reboots:** Defer update restarts during a stream, and make sure dirty-state reconciliation runs after an update reboot.
- **Logging and diagnostics:** Structured logs from every component, a session timeline (connect, DO, isolation, disconnect, restore, verification results) and a one-click diagnostics export in the Control Center. Display bugs depend on specific GPU and monitor combinations, so user reports cannot be debugged without this.
- **Test matrix:** Phase 1 sign-off needs a defined hardware matrix: NVIDIA, AMD and Intel GPUs, laptops with hybrid graphics, single and multi-monitor setups, HDR and SDR monitors, and sleep, hibernate and power-loss recovery.
- **Anti-cheat detection:** Specify how titles with kernel anti-cheat are detected (for example, known EAC, BattlEye and Vanguard files or services) before Process Suspend is offered.

## 4. Iterative Delivery Roadmap (Ship Fast, Iterate Cleanly)

### Phase 0: Validation Spikes (3–5 days, before Phase 1)

Goal: Prove or disprove the assumptions Phase 1 depends on before writing production code. Each spike ends with a short written result, and Phase 1 starts only once 0.1 and 0.3 have confirmed or revised the design.

- **Milestone 0.1 (Apollo Session Semantics):** Record exactly when Apollo runs DO and UNDO for connect, disconnect, Quit App, client crash, network loss and host sleep, and which environment variables (client name/ID, resolution, HDR) hooks receive. Outcome: the disconnect signal that starts the grace timer.
- **Milestone 0.2 (SudoVDA Timing & Baseline Filtering):** Measure when SudoVDA appears and detaches relative to DO/UNDO, and confirm virtual displays can be reliably identified and excluded from the Idle Baseline.
- **Milestone 0.3 (Display Restore vs. Windows Persistence):** Disable physical monitors, detach SudoVDA, restore the baseline, and confirm the result holds after Windows applies its own remembered layout, including HDR state.
- **Milestone 0.4 (Audio Role Switching):** Confirm IPolicyConfig switching and verification across all three roles on current Windows 11 builds, including the Steam Streaming Speakers fallback.

### Phase 1: MVP — "One-Click Console Mode" (Weeks 1–2)

Goal: End-to-end automatic desktop isolation and bulletproof restoration with zero UI rules.

- **Milestone 1.1 (Core IPC & State Engine):** Stand up .NET 10 Windows Service, System Tray User Agent, Named Pipe IPC, and SQLite state store with Continuous Idle Baseline tracking.
- **Milestone 1.2 (Display & Audio Engine):** Implement DisplayConfig physical monitor disable/restore (with black-screen safety fallback) and 3-role Core Audio switching + Steam Streaming Speakers anti-fallback verification.
- **Milestone 1.3 (Apollo Hook Integration & Recovery):** Wire Apollo global DO/UNDO hooks, dropout grace timer, and sleep/boot dirty-state reconciliation.
- **Milestone 1.4 (Minimal Tray & Control Center):** Ship a clean WinUI 3 window with a single **Console Mode** toggle, current session status, and a manual **"Restore Desktop Now"** emergency button, plus a client pairing screen (Moonlight PIN entry and paired-client list).

### Phase 2: Zero-Config Game Library & Shim (Weeks 3–4)

Goal: Eliminate Steam Big Picture friction and manual .exe setup.

- **Milestone 2.1 (Auto-Discovery Scanner):** Build Steam, Xbox/Game Pass, Epic Games and GOG Galaxy parsers with filesystem watchers.
- **Milestone 2.2 (Apollo apps.json Sync):** Sync discovered games + cover art into Apollo automatically.
- **Milestone 2.3 (nexus-launch.exe Shim):** Implement URI launcher + install-folder process tree tracking so Moonlight/Artemis direct-launches track game lifetime accurately.

### Phase 3: Per-Client Profiles & Game Policies (Weeks 5–6)

Goal: Tailored experiences for TV vs. Handheld vs. Tablet.

- **Milestone 3.1 (Client Device Profiles):** Detect connecting client name/ID from Apollo environment variables and apply per-device presets (HDR toggle, audio endpoint, power plan).
- **Milestone 3.2 (Per-Game Disconnect Policies):** Add graceful close and offline-safe process suspend (NtSuspendProcess) with anti-cheat safety guards.

### Phase 4: Visual Rule Builder & Controller Quick Menu (Weeks 7–8)

Goal: Expose full extensibility without config files or scripts.

- **Milestone 4.1 (Trigger -> Condition -> Action Engine):** Generalize hardcoded session steps into composable IAutomationAction plugins persisted in SQLite.
- **Milestone 4.2 (WinUI 3 Visual Rule Builder):** Build the no-code rule editor (When [Trigger] + If [Condition] -> Do [Actions]).
- **Milestone 4.3 (Bundled Installer & Controller Chord Overlay):** Package Apollo + SudoVDA + Nexus into a unified silent installer and add a gamepad chord (Guide + Start) overlay for switching games or ending sessions without Big Picture.

## 5. Multi-Agent Implementation Breakdown

- **Agent 1 (Host & IPC Core):** Windows Service, User Agent tray host, ACL Named Pipe transport, SQLite schema & crash recovery state machine.
- **Agent 2 (Display & Audio Native Interop):** DisplayConfig topology snapshots/isolation, SudoVDA detach polling, Core Audio IPolicyConfig 3-role switcher.
- **Agent 3 (Apollo Bridge & Game Shim):** Apollo DO/UNDO CLI bridge, apps.json writer, nexus-launch.exe URI & process-tree tracker.
- **Agent 4 (Game Library Discovery):** Steam VDF/ACF, Xbox PackageManager, and Epic .item scanners + artwork resolver.
- **Agent 5 (WinUI 3 Control Center):** Native dashboard, Console Mode toggle, game policy list, and visual Trigger/Action rule builder.

**Shared contracts first:** Before agents work in parallel, define the session state model, the SQLite schema and the IPC message contracts in one shared project. Every agent builds against those contracts instead of its own models.
