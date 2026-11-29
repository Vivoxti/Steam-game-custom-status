# Steam Game Custom Status — Project Context

Internal reference for repository-aware assistance. This file is the canonical detailed project context and should stay aligned with [`../README.md`](../README.md).

## Agent snapshot

- This is a tray-first WPF Windows app packaged as a single self-contained `exe`.
- The app is intended to be added to Steam as a `non-Steam game`.
- The main feature is renaming the Steam-displayed title by editing `shortcuts.vdf` for the **current executable path**.
- The app normally starts without opening the main window.
- Closing the main window hides it to tray instead of exiting the process.
- Only one active tray instance should survive at a time.
- Steam-launched instances have priority over normal launches when single-instance decisions are made.
- Desktop shortcuts must launch through `steam://rungameid/...`, not by starting the executable directly.
- After rename, the app may restart Steam automatically when it is safe to do so, using a hidden external helper to restart Steam and optionally relaunch through Steam.
- The UI exposes Steam registration state, the current Steam name, and an Active/Inactive indicator for Steam presence.
- A `Launch via Steam` action is available when the shortcut exists but the current instance was started outside Steam.
- User-facing instructions should prefer the published executable path, not Debug output paths.

## Do not break

### Tray and window behavior

- Preserve tray-first startup.
- Preserve hide-to-tray on window close.
- Preserve tray icon availability and the tray menu as the primary interaction model.
- Keep UI changes compact and aligned with the current dark Windows 11-style direction.

### Single-instance behavior

The current priority rules are intentional and should remain stable:

- if a normal instance is already running and a new normal instance starts, the new one takes priority and the old one exits;
- if a normal instance is already running and a Steam-launched instance starts, the new Steam-launched instance takes priority and the old one exits;
- if a Steam-launched instance is already running and a normal instance starts, the current Steam-launched instance is kept and the new launch exits;
- if a Steam-launched instance is already running and a new Steam-launched instance starts, the new Steam-launched instance takes priority.

This keeps the instance actually launched by Steam preferred when applicable.

### Steam integration invariants

- Match the Steam shortcut by the current executable path.
- Keep compatibility with `userdata/<steamid>/config/shortcuts.vdf`.
- Create a `.bak` backup before writing `shortcuts.vdf`.
- Keep the current backup behavior that replaces `shortcuts.vdf.bak` and cleans up legacy timestamped backup files.
- Keep desktop shortcut generation based on `steam://rungameid/<id>`.
- Preserve the `Launch via Steam` flow based on `steam://rungameid/<id>`.
- Prefer the published executable path in instructions and messages when referencing what should be added to Steam.

## Core runtime behavior

### Startup and tray flow

- The app is a `WinExe` and does not rely on `StartupUri`.
- `NotifyIcon` is used for tray integration.
- The tray menu contains `Open`, `Nintendo Switch…`, `Start with Windows`, `Exit`, context-dependent Steam actions, and a disabled Switch status line while the Switch feature is enabled.
- `Start with Windows` toggles the per-user `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` value `SteamGameCustomStatus` = quoted current exe path. Autostart intentionally starts the exe directly into the tray (not via `steam://rungameid`), so no custom Steam status is shown until a Steam launch; the Switch feature does not need a Steam-launched tray app. On every primary start, an existing entry whose exe no longer exists is repointed to the current exe; an entry for another existing copy is left alone.
- The tray icon mirrors Steam activity: white while active, gray while inactive, red (`Assets/IconSwitch.ico`) while the Switch presence status is Playing; red takes precedence.
- When the current executable is registered in Steam, the tray can expose `Rename`, `Create Desktop Shortcut`, and optionally `Launch via Steam`.
- Double-clicking the tray icon opens the control window.
- When the main window is opened, the current Steam registration state is refreshed.
- While the app is currently active in Steam, a low-frequency timer rechecks activity so tray and indicator can fall back to inactive after Steam stops reporting the shortcut as running.
- Steam restart/relaunch is handled by a hidden external helper so the main app executable does not stay alive in an internal helper mode after a Steam-launched session ends.

### Main window behavior

- The window shows whether the current executable is registered in Steam as a non-Steam game.
- When found, the UI shows the current Steam entry name and enables `Rename` and `Create Desktop Shortcut`.
- When found outside a Steam launch, the UI also exposes `Launch via Steam`.
- When not found, the rename and shortcut actions are hidden and the user is guided toward adding the published executable to Steam.
- The UI shows a green/red Steam activity indicator with explanatory tooltip text.
- The missing-state action opens Steam to the add-game flow and surfaces the current executable path for manual selection.
- The current compact window size is approximately `380 x 516` (including the Nintendo Switch card).
- The window is borderless, dark themed, and not shown in the taskbar.
- Inline success and warning messages are used for some actions while the window is open.

### Steam presence check

The app checks whether the current executable exists among Steam non-Steam shortcuts.

Matching rule:

- only the entry whose `Exe` value matches the path to the current running executable is considered the correct one;
- Debug builds or copies from a different folder will not match the published entry.

Steam activity rule:

- the shortcut is considered active when either the app was launched through Steam or Steam's `RunningAppID` matches the matched shortcut `appid`.
- for live UI/tray updates, a Steam-launched session may initially be treated as active and then rechecked against `RunningAppID` on a low-frequency timer while active.

### Rename flow

Rename behavior is implemented around the following flow:

1. Determine the current executable path.
2. Find the Steam installation path.
3. Locate `Steam\userdata\<steamid>\config\shortcuts.vdf`.
4. Read the binary VDF structure.
5. Find the non-Steam entry matching the current executable path.
6. Update `AppName`.
7. Create a `.bak` backup.
8. Save the file back in Steam-compatible format.

Rename dialog UX notes:

- the rename dialog keeps manual free-text entry as the primary action;
- while typing, it surfaces hybrid game-name suggestions: immediate offline matches from an embedded curated multi-console exclusives catalog spanning current platforms back to the PS3/Xbox 360 era, plus online Steam Store search results when available;
- suggestions are assistive only and must never block custom naming or successful rename submission;
- online suggestion lookup is debounced in the dialog, cancels stale requests, uses a short timeout, and falls back cleanly to offline-only behavior when the network or API is unavailable;
- the online layer keeps a small in-memory exact-query cache and may reuse stale cached results as a graceful fallback during transient failures;
- the suggestion layer remains intentionally extensible so richer providers can still be added later without rewriting Steam rename logic.

Lookup and write notes:

- the parser reads Steam's binary VDF object structure directly;
- path normalization trims surrounding quotes and launch arguments before comparing the executable path;
- a rename only touches entries whose `Exe` field resolves to the current executable path.

### Steam restart behavior after rename

- After a successful rename, the app tries to apply the change immediately.
- If Steam is not running, the rename is saved without starting Steam.
- Automatic restart happens only if no other Steam game is currently running.
- If this exact non-Steam game is the running one, Steam may still be restarted.
- If the app is running outside Steam, only Steam is restarted and the app keeps running.
- If the app is running through Steam, the current instance closes, Steam restarts, and the app is launched again through `steam://rungameid/...`.
- If another game is running, automatic restart is skipped and the rename must be applied by a later manual Steam restart.
- The restart is coordinated by a hidden external helper that waits for the app process to exit when needed, restarts Steam, and optionally relaunches through `steam://rungameid/...`.
- On a real app exit, the app also schedules a best-effort stale-`RunningAppID` cleanup if Steam still points at this shortcut after the process is gone.

### Desktop shortcut behavior

- Desktop shortcut creation now produces a `.lnk` file so Windows can pin it to Start and the taskbar more reliably.
- The shortcut still launches through `steam://rungameid/<id>`.
- The generated shortcut uses the current executable as its icon source.
- Internally, the `.lnk` targets `explorer.exe` and passes the `steam://rungameid/...` URI as an argument so the launch stays Steam-driven instead of starting the app shortcut directly.
- The shortcut file name is based on the current executable file name and sanitized for Windows file-system rules.
- If a matching legacy `.url` with the same base name already exists and points to the same `steam://rungameid/...` target, the workflow replaces it with the new `.lnk`.
- This matters because starting the executable directly outside Steam usually does not produce the intended non-Steam game status.

### Launch-via-Steam behavior

- The `Launch via Steam` action is only relevant when the current executable is already registered and the current instance was started outside Steam.
- It launches `steam://rungameid/<id>` for the current shortcut and then exits the current instance so Steam owns the running session.
- Failures in this flow are surfaced as inline warnings in the main window.

### Open-Steam behavior

When the app is not yet found in Steam:

- it first tries to open Steam directly into the add-non-Steam-game flow;
- if that fails, it falls back to opening Steam normally;
- if Steam cannot be opened automatically, the app shows the current executable path for manual addition.

### Single-instance implementation notes

- Single-instance coordination is implemented with a per-user local mutex and a named pipe server/client exchange.
- New launches send a small JSON startup message describing whether they were Steam-launched.
- The existing instance either activates itself or yields ownership so the new instance can become primary.
- Steam-launched instances intentionally win over normal launches.

### Launch-context detection notes

- Steam launch detection walks the parent-process chain up to a limited depth.
- It uses `NtQueryInformationProcess` to read parent process IDs and checks whether any ancestor process is `steam`.

### Nintendo Switch presence

Optional feature that mirrors the game played on Nintendo Switch / Switch 2 into Steam.

- Nintendo's Coral (NSO app) API does not return your own presence, only friends'. A secondary "bot" Nintendo Account that is friends with the user's main account signs in, and the main account's presence is read from the bot's friend list.
- Coral access goes through `tools/nxapi-bridge`: nxapi (`1.6.1-next.257`) bundled with esbuild into a Node 24 single-executable app, brotli-compressed to `dist/nxapi-bridge.exe.br` and embedded as resource `SteamGameCustomStatus.Assets.nxapi-bridge.exe.br`. On first use it is extracted to `<data>\bin\nxapi-bridge-<hash>.exe`. The bridge needs nxapi's third-party `f`-token service (nxapi-znca-api / nxapi-auth) and uses nxapi's public CLI client id.
- The C# side talks to the bridge through CLI commands with one JSON object per stdout line (`auth-url`, `login`, `status`, `logout`, `friends`, `presence`, `watch`, `version`); the protocol is documented in `tools/nxapi-bridge/README.md`.
- `NintendoPresenceMonitor` keeps one `watch` process alive (restart with backoff; fatal codes `not_logged_in`, `auth_failed`, `friend_not_found`, `bridge_missing` stop it). Poll interval 1–5 minutes, never below 60 s in the app.
- A title counts as played when the presence state is `ONLINE` or `PLAYING` and the game has a name (same rule as nxapi's Discord presence).
- Steam cannot rename a non-Steam game without a restart, so every Switch title gets its own non-Steam shortcut in the active Steam user's `shortcuts.vdf`: `Exe` is this executable, `LaunchOptions` is `--switch-presence-hold <key>` (key = first 12 hex chars of SHA-256 of the upper-cased title), tag `Nintendo Switch`, icon downloaded from Nintendo artwork into `<data>\icons`.
- Shortcuts whose `LaunchOptions` contain `--switch-presence-hold` are ignored by the app's own shortcut lookup and rename.
- While a title is played, the app launches its shortcut via `steam://rungameid/...`. Steam starts this executable in **holder mode** (`SwitchPresenceHolder`): no tray, no single-instance registration, no Steam cleanup. It waits on the named event `Local\SteamGameCustomStatus_<user>_Hold_<key>` and exits when the tray app sets it or when the tray app's single-instance mutex has been gone for about 6 seconds.
- A new or moved title shortcut is written only right before a Steam restart (or when Steam is not running). The restart is skipped while another Steam game is running (status "pending") and is rate-limited to once per 10 minutes per title. If a launch does not produce a holder within 25 s, Steam is assumed not to know the shortcut yet and is restarted.
- A Steam-launched tray app is relaunched through its own shortcut after such a restart, the same as in the rename flow. Otherwise the restart helper relaunches the title shortcut directly.
- A real exit stops the holders, so the Switch status ends. A single-instance handoff keeps them running.
- Persistent data lives in the portable folder `SteamGameCustomStatus.data` next to the exe, or in `%LOCALAPPDATA%\SteamGameCustomStatus` when that folder is read-only:
  - `nintendo.json` — settings;
  - `nxapi\` — bot session token, stored in plain text by nxapi;
  - `bin\` — the extracted bridge;
  - `icons\` — downloaded title artwork;
  - `webview\` — WebView2 profile.
- UI:
  - the tray menu has a `Nintendo Switch…` item and, when active, a disabled status line;
  - the main window has a Nintendo Switch card;
  - `NintendoSetupDialog` handles bot sign-in, friend selection, the enable toggle and the interval;
  - `NintendoLoginWindow` hosts WebView2, intercepts the `npf71b963c1b7b6d119://auth` redirect, and has a paste-the-link fallback that uses the browser.

## Build and publish facts

Canonical command for delivering the current executable:

```powershell
dotnet publish -c Release
```

Important current project settings from `SteamGameCustomStatus.csproj`:

- `TargetFramework = net10.0-windows`
- `RuntimeIdentifier = win-x64`
- `PublishSingleFile = true`
- `SelfContained = true`
- `UseWPF = true`
- `UseWindowsForms = true`
- `IncludeNativeLibrariesForSelfExtract = true`
- `tools\**` is excluded from default items. The `BuildNxapiBridge` target runs `npm ci && npm run build` in `tools/nxapi-bridge` when `dist/nxapi-bridge.exe.br` is missing; skip it with `-p:SkipNxapiBridgeBuild=true`. Without the bridge the app builds with a warning and the Switch feature reports itself unavailable.
- The bridge adds about 27 MB to the published exe; single-file compression stays off so the runtime is not inflated into memory.

Expected published executable path (relative to repository root):

```text
bin\Release\net10.0-windows\win-x64\publish\SteamGameCustomStatus.exe
```

Release verification checklist:

- confirm `dotnet publish -c Release` succeeds
- verify tray-first startup still opens no main window initially
- verify closing the main window still hides to tray instead of exiting
- verify tray icon mirroring remains gray while inactive, white while active, and red while a Switch title is shown
- verify `Start with Windows` toggles the Run entry and the app starts into the tray after sign-in
- verify Nintendo sign-in with the bot account, friend selection, and that a played Switch title appears in Steam (first title restarts Steam once)
- verify the registered/missing Steam states still render correctly in the main window
- verify rename still creates `shortcuts.vdf.bak` and keeps manual free-text naming intact
- verify `Launch via Steam` remains available only for registered shortcuts launched outside Steam
- verify desktop shortcuts still launch through `steam://rungameid/...`

## File map

- `App.xaml` / `App.xaml.cs` — startup, tray icon, lifecycle, dynamic tray actions, Steam relaunch exit handling, and safe exit cleanup scheduling
- `UI/Windows/MainWindow.xaml` / `UI/Windows/MainWindow.xaml.cs` — control window, status refresh, Steam activity indicator, inline messages, and hide-to-tray behavior
- `UI/Dialogs/RenameDialog.xaml` / `UI/Dialogs/RenameDialog.xaml.cs` — rename entry dialog
- `Suggestions/` — rename-dialog game-name suggestion contracts, embedded catalog source, Steam Store online source, and aggregation service
- `Steam/SteamShortcutRenamer.cs` — `shortcuts.vdf` parsing, lookup, backup, update, activity detection, desktop shortcut creation, and open-Steam helpers
- `Workflows/RenameShortcutWorkflow.cs` — rename workflow orchestration
- `Workflows/SteamRestartWorkflow.cs` — safe Steam restart and optional relaunch flow orchestration
- `Infrastructure/SteamLifecycleGuard.cs` — hidden PowerShell helpers for Steam restart sequencing and stale running-state cleanup
- `Workflows/DesktopShortcutWorkflow.cs` — `steam://rungameid/...` desktop shortcut workflow
- `Workflows/OpenSteamAddGameWorkflow.cs` — opening Steam to add a non-Steam game
- `Infrastructure/SingleInstanceCoordinator.cs` — single-instance rules and instance priority handling
- `Infrastructure/LaunchContextDetector.cs` — detecting whether the app was launched through Steam or normally
- `Infrastructure/WindowsAutostart.cs` — `HKCU\...\Run` start-with-Windows entry
- `Properties/AssemblyInfo.cs` — WPF theme assembly metadata
- `Nintendo/NxapiBridge.cs` — bridge extraction, CLI calls, JSON models
- `Nintendo/NintendoPresenceMonitor.cs` — long-running `watch` process with restart/backoff
- `Nintendo/SwitchPresenceController.cs` — presence → per-title Steam shortcut, holder launch, Steam restart decisions
- `Nintendo/SwitchPresenceHolder.cs` — headless holder mode launched by Steam
- `Nintendo/NintendoSettings.cs` / `Infrastructure/AppDataLocation.cs` — settings and the portable data folder
- `Steam/SteamShortcutRenamer.SwitchGames.cs` — per-title Switch shortcuts in `shortcuts.vdf`
- `UI/Dialogs/NintendoSetupDialog.*`, `UI/Dialogs/NintendoLoginWindow.*`, `Workflows/NintendoSetupWorkflow.cs` — Switch setup UI
- `tools/nxapi-bridge/` — Node bridge sources and build script (AGPL-3.0, see its README/NOTICE)
- `Assets/Icon.ico` — application icon used for publish output and tray branding
- `Assets/IconInactive.ico` / `Assets/IconSwitch.ico` — gray inactive and red Switch-playing tray icons
- `SteamGameCustomStatus.csproj` — packaging and publish settings

## Directory layout

- `UI/` — WPF windows and dialogs
- `Workflows/` — user-triggered flows that orchestrate UI and Steam operations
- `Steam/` — Steam-specific parsing, lookup, and persistence logic
- `Infrastructure/` — process-launch, single-instance, and data-folder helpers
- `Nintendo/` — Nintendo Switch presence: bridge client, monitor, controller, holder mode, settings
- `Properties/` — assembly-level metadata
- `Assets/` — static application assets
- `tools/nxapi-bridge/` — Node sources for the embedded Nintendo bridge (not compiled into the C# project directly)

## Known limitations

- The app only works with the non-Steam entry whose `Exe` exactly matches the current executable path.
- Starting the executable directly outside Steam does not provide the intended Steam running-status behavior.
- Windows autostart only starts the tray app; it never launches through Steam.
- The tray interaction currently relies on `ContextMenuStrip`, not a custom WPF tray menu.
- Steam activity detection depends on Steam exposing the expected `RunningAppID` registry value or on the app being started through Steam.
- The Switch feature is unofficial: it depends on nxapi and its third-party token service and can break when Nintendo updates the NSO app. Nintendo sign-in is limited to 4 attempts per hour, and Switch status lags by the poll interval (1–5 minutes).
- Each new Switch title needs one Steam restart, which is postponed while another Steam game is running.

## Workflow expectations for future changes

- Prefer small, targeted edits over broad refactors.
- If changing Steam integration, trace the flow through `SteamShortcutRenamer`, `RenameShortcutWorkflow`, and `SteamRestartWorkflow` together.
- If changing rename suggestions, preserve compact keyboard-friendly behavior, keep manual custom names working even when suggestion sources are unavailable, and retain the offline-first + online-enrichment model.
- If changing startup or activation logic, also inspect `SingleInstanceCoordinator` and `LaunchContextDetector`.
- If changing window and tray behavior, verify both tray-first startup and hide-to-tray behavior still work.
- After code changes, validate the affected files and run an appropriate .NET build or publish command.

## Recommended future improvements

- Add explicit selection if multiple Steam shortcut candidates ever need to be supported.
- Display the current `AppName`, `appid`, and `rungameid` more explicitly in the UI.
- Optionally let autostart launch through Steam for users who want the custom status permanently.

