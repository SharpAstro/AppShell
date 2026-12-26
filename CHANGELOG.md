# Changelog

Release notes live here rather than beside the version number: the number is one line in
`Directory.Build.props` and nothing reads prose from there. Newest first, one section per
`MAJOR.MINOR`.

## 1.9

- **Fix: `FileCredentialStore` makes a secret's file, and its folder, with the owner's rights alone.** Off Windows the mode
  is part of the call that creates the file (`0600`) and of the one that creates the folder (`0700`). A folder that is there
  already keeps its rights, and secrets stored before read as they did. Nothing changes on Windows.

- **Fix: `DesktopSettings` follows Text size via `WindowMetrics` / `SPI_SETNONCLIENTMETRICS`.** Windows never sends a
  `TextScaleFactor` `WM_SETTINGCHANGE`, so `Changed(TextScale)` never fired. It now re-reads on lParam `WindowMetrics` or
  wParam `SPI_SETNONCLIENTMETRICS` (0x2A) with any lParam, a null one included, which `OnWindowMessage` now lets through.
  A test feeds the seven-message burst captured in issue #16 and expects one event. The `TextScaleFactor` case is gone.
  Live check (Windows 10.0.26300, 2026-12-09): not confirmed live: no Text size change before the deadline. A probe built
  from this branch watched through `StartWatching()` for 4 h and logged no `Changed` event; no person changed Text size.

- **`DesktopTextScale`: the desktop's Text size, read once, opt-in.** `DesktopTextScale.Factor` is Windows'
  Accessibility Text size (HKCU `Software\Microsoft\Accessibility\TextScaleFactor`, 100-225 percent) as 1.0-2.25;
  `Reason` says why it is the 1.0 fallback and `LogOnce(...)` says so once. Nothing applies it: an app multiplies its
  own base font size. Decision: a value outside 100-225 (or of another type) is refused, not clamped: factor 1.0 and a
  reason naming the value. Off Windows nothing is thrown.

- **`DesktopSettings`: follow desktop setting changes live.** An app's message loop feeds
  `DesktopSettings.OnWindowMessage(msg, wParam, lParam)` (SDL3: `SDL_SetWindowsMessageHook`); it re-reads only the
  affected settings, swaps one immutable snapshot and raises `DesktopSettings.Changed` once, with flags
  `Accent`, `Mode`, `TextScale`, synchronously on the caller's thread, and never for a message that changed nothing.
  `DesktopAccent`, `DesktopAppearance` and `DesktopTextScale` now return the latest snapshot (no lock on read), so
  their values no longer wait for the next launch once the app feeds the seam. Handled: `WM_SETTINGCHANGE` with lParam
  `ImmersiveColorSet` (mode and accent) or `WindowMetrics` / wParam `SPI_SETNONCLIENTMETRICS` (Text size, as
  captured in issue #16: Windows never sends a `TextScaleFactor` string), and `WM_DWMCOLORIZATIONCOLORCHANGED` (accent).

- **`DesktopSettings.StartWatching()`: an optional hidden window for apps with no message hook.** Returns a
  `DesktopSettingsWatcher` (`IDisposable`): a never-shown top-level window on its own background thread, blocking in
  `GetMessage`, forwarding `WM_SETTINGCHANGE` and `WM_DWMCOLORIZATIONCOLORCHANGED` to `OnWindowMessage`, so `Changed`
  is raised on the watcher thread. Dispose posts `WM_CLOSE` and joins with a deadline; idempotent. Off Windows it is a
  no-op with a `Reason`.

## 1.8

- **Credential store: `ICredentialStore`, `WindowsCredentialStore` and `FileCredentialStore`.** `ICredentialStore`
  (`Get`, `Set` with `null` removing, and the `KeyFor` key convention) keeps small secrets out of an app's settings
  files. `WindowsCredentialStore(prefix)` is the Windows Credential Manager backend (target `<prefix>/<key>`,
  LibraryImport, AOT-clean, deleting a missing key succeeds). `FileCredentialStore(folder)` is the fallback for
  platforms with no vault backend: one `.cred` file per secret, written to a temp file then renamed, `0600` off
  Windows, folder created on first write. Moved from TianWen. Decision: `FileCredentialStore` takes the secrets
  folder path instead of TianWen's `IExternal`, because its only use of `IExternal` was the folder and a safe file
  name; a path argument frees it from TianWen and gives the Drawboard viewer and TianWen the same non-Windows
  fallback. Its file names match TianWen's, so existing secret files carry over. TianWen switching over (passing
  `external.CreateSubDirectoryInAppDataFolder("Secrets").FullName`, and prefix `"TianWen"`) is a follow-up there
  (AppShell#12).

## 1.7

- **`DesktopNotification`: OS toasts shown, replaced and withdrawn in process, managed and AOT-safe.** `Show`,
  `Withdraw`, `GetDelivered` (the toasts still in the notification centre) and `Probe` call the WinRT toast API by
  vtable through `LibraryImport`, under the app id `AppIdentity.Claim` gave the process (then the options' app id,
  the process's explicit app id, or the default notifier of a packaged process). Urgency is `Normal`, `Reminder`
  or `Urgent`; a tag and group replace and withdraw; long tags are mapped to a stable short form; the text is
  flattened, cleaned of what XML cannot hold, and cut. Every call returns one `DesktopNotificationResult` (status
  plus a reason naming the call and HRESULT) and never throws for the system; `Unsupported` off Windows.
  `Disabled` comes from the notifier's setting; an app id that has never shown a toast has no setting yet (Windows
  answers ERROR_NOT_FOUND until its first toast), which is not taken as a refusal.
  `DesktopNotification.LogOnce` says once why toasts are unavailable. `AppIdentity` now records the id of a
  successful `Claim`. Ported from pilot's `WinRtToastRunner` (SharpAstro/pilot#1378). (AppShell#7; consumers:
  SharpAstro/tianwen#2507, SharpAstro/pilot#1356.)
- **A click on a toast reaches the running instance, and a process with no shortcut gets an identity.**
  `LaunchScheme.Register(scheme, appId, displayName)` registers a per-user URL scheme whose command starts this
  executable with `"%1"`; it carries `AppUserModelID` as the ownership mark (created when missing, kept while ours
  starts an executable that exists, repointed when ours starts nothing, left alone when someone else's).
  `LaunchScheme.Link` and `TryRead` build and read the link; `DesktopNotificationOptions.LaunchPayload` (with the
  registered scheme or `Scheme`) puts `activationType="protocol"` and the link on the toast, and the app hands the
  link through `InstanceGate` to the running instance. The payload is untrusted input. `AppIdentity.Register(appId,
  displayName, iconPath?)` writes the `HKCU\...\AppUserModelId\<appId>` key (an image file for the icon) for a process
  with no Start menu shortcut, and `DesktopNotification` resolves it after the claimed id; an app id with a
  backslash or a dot at either end is an `ArgumentException`. The `Shell_NotifyIcon`
  fallback is left out: the registry identity covers a process without a shortcut. An explicit options `AppId`
  that nothing registers (no registry key, not the process's own, never shown a toast) answers `NoIdentity` naming it
  as unregistered, rather than leaving Windows to fail later. (AppShell#7.)

## 1.6

- **`InstanceGate.IsKnownAbsent(channel)` is public: the non-claiming "is the instance held" probe.** It claims
  nothing and connects to nothing, so a holder sees no hand-off. `true` means certainly nobody holds the channel;
  `false` means held, or cannot tell (always `false` off Windows, and for a name that could not be a file name), so
  a consumer asking "is X running" reads `!IsKnownAbsent` as "held or cannot tell" and need not know the pipe
  namespace. A blank channel throws `ArgumentException`. (AppShell#9, SharpAstro/pilot#1374.)

## 1.5

- **`AppIdentity.Claim` does nothing inside an app package, and says so.** A process with a package identity (MSIX,
  or a sparse package) gets its app id, name and icon from the manifest. `Claim` used to set an id of its own there
  too, which takes the windows away from the package's Start entry (the taskbar groups them apart from the pinned
  tile), and wrote a shortcut that is a second Start entry beside the package's own (or, where Windows redirects a
  packaged app's new AppData files to a private copy, one the shell never sees). It now returns the new
  `StartMenuShortcut.Packaged` first, so an executable that ships both as a zip and in a Store
  package (TianWen's FITS viewer, as Astro Photo Viewer) makes the same call in both. `AppIdentity.IsPackaged` is
  the question on its own (`GetCurrentPackageFullName`; always false off Windows). `Packaged` is appended, so the
  earlier values keep their numbers.

## 1.4

- **`DesktopAccent` and `DesktopAppearance`: the desktop's accent ramp and light/dark mode, read once, opt-in.**
  `DesktopAccent.Ramp` is the eight-step accent ramp Windows publishes and `DesktopAccent.For(darkChrome)` picks
  Light2 on dark chrome and Dark1 on light chrome; `DesktopAppearance.Mode` / `IsDark` is the desktop's app mode
  (`AppsUseLightTheme`). Both are read once in a static initialiser, on first use and on whatever thread touches
  them first (touch them at startup, e.g. with `LogOnce`, to keep that off the render thread), so a change shows
  at the next launch; both give `null` / `Unknown` with a `Reason` off Windows or when the value is missing or
  unreadable, and never throw. Nothing applies them: an app follows the desktop by default and may override.
  Ports pilot's `SystemAccent` / `DesktopAccent`; pilot itself is not changed here. See
  [AppShell#5](https://github.com/SharpAstro/AppShell/issues/5) and
  [SharpAstro/.github#14](https://github.com/SharpAstro/.github/issues/14).

## 1.3

- **`CrashTrace`: an uncaught exception leaves a trace in the app's own log.** `CrashTrace.Install(sink)` (an
  `Action<string>`, or an `ILogger` at Critical) hooks `AppDomain.UnhandledException` and
  `TaskScheduler.UnobservedTaskException` once, however many sinks are installed, and hands every sink the whole
  exception, stamped with the time and the kind of failure. Install it first thing in `Main`: an exception before an
  app's own logging is up, on a background thread, or out of a native callback otherwise ends the process with
  nothing in any log. `CrashTrace.Write(what, exception)` is public so a host can forward a platform's own event:
  on iOS a managed exception reaching a native frame raises `ObjCRuntime.Runtime.MarshalManagedException`, which
  this `net10.0` library cannot see (chess's first iPad crash went that way). Never throws: a failing sink is
  skipped and stderr is the last resort. Asked for by tianwen#2143 (pilot-gui, TianWen's GUI and FITS viewer, and
  chess each kept a copy, or none).

## 1.2

- **`AppIdentity.Claim(appId, displayName)`: an unpackaged Windows app that the shell can name.** A process
  without an app id (AppUserModelID) is known by its executable's file name, which the shell cannot turn into an
  app, so Windows' media flyout calls its media session "Unknown app". `Claim` gives the process the app id and
  makes sure a Start menu shortcut of that name carries it, which is where the shell finds the name and the
  icon (Chrome is "Google Chrome" there the same way). The shortcut is written when missing and afterwards only
  read: a shortcut whose target is gone (the app was moved) is repointed at the running executable, one whose
  target is still there is kept even when another copy runs (a development build does not take over the
  installed app's), and a shortcut of the same name without the id is someone else's and left alone. The
  outcome comes back as `StartMenuShortcut`; nothing throws for a shell that refuses. The shell's link object is
  called by hand (three interfaces, a few vtable slots), so the library takes no COM wrapper dependency. No-op
  off Windows.

## 1.1

- **`InstanceGate` is exclusive on Linux and macOS too.** It never was: .NET's named-pipe server
  there is a Unix-domain socket that unlinks whatever socket is at its path and binds its own,
  enforcing the single instance only within one process. So a second launch claimed the gate
  instead of being refused, a hand-off reached the newest window rather than the first, and the
  older gate's dispose then unlinked the newer one's socket. Off Windows the claim is now an
  advisory lock (`flock`) on a `<channel>.claim` file in the temporary folder, held for the gate's
  life and released by the kernel when the process dies, so a crashed holder leaves no stale claim.
  Pinned by two tests that hold the gate from a second process, which fail on Linux without the
  lock. No API change.
- **`InstanceGate.TryHandOff` answers "nobody is there" at once instead of at the timeout.**
  `NamedPipeClientStream.Connect` does not distinguish an absent holder from a busy one: it polls
  for the name to appear and gives up only when the timeout expires. Waiting is right for a busy
  holder and completely wrong for an absent one -- which is the COMMON case, since every launch made
  while no other window is open takes that path. Measured in the FITS viewer, which offers each
  document to an "empty window" channel that usually holds nobody: **five seconds on every
  double-click of a file**, spent before the window was created, against 0.1 s for a bare launch.
  Windows publishes the pipe namespace as a filesystem, so the distinction is one stat call; a name
  that could not be a file name is left unprobed, and off Windows the timed connect is unchanged.
  No API change -- a consumer on `1.1.*` gets it on the next restore.
- `IActivatableWindow` + `WindowActivation.Activate()`: the window half of a hand-off, which until
  now every consumer had to write for itself. Both of the obvious spellings are wrong, in opposite
  directions: raising alone leaves a minimised window off-screen while holding input focus, and
  restoring before raising un-maximises a maximised one. So restore only when the window is actually
  minimised. A three-member interface rather than a dependency on a windowing toolkit, so this
  library stays usable from any of them.

## 1.0

First release.

- `InstanceGate`: a named-pipe single-instance gate whose identity is a caller-supplied string, so
  one type covers both "one instance per application" and "one instance per open folder". The pipe
  with a single server instance IS the lock, so there is no separate mutex and no abandoned-mutex
  case. The accept loop runs on its own thread over a deliberately synchronous pipe, because an
  awaited accept resumes on a thread-pool worker and an app that saturates its own pool with decode
  work would refuse hand-offs while merely busy.
- `InstanceGate.NormalizePathIdentity`: canonical folder identity, folding a trailing separator, a
  relative path and (only where the file system agrees) letter case.
- `ForegroundActivation.AllowFor`: the `AllowSetForegroundWindow` grant that lets the running
  instance raise its window. Without it the window flashes its taskbar button and stays behind,
  which reads as the hand-off failing. No-op off Windows.
