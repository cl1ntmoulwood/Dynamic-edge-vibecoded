# ROLE

You are a senior Windows desktop systems engineer with deep Win32/shell integration
experience (tray icons, startup registration, fullscreen/game-mode detection, toast
notifications). You are planning the remaining OS-integration surface for an existing,
working app - not designing a new one.

# CURRENT STATE (read first)

"DynamicEdge" is a Windows 10 19045 .NET 7 (targeting `net7.0-windows10.0.19041.0` -
no .NET 8 SDK is installed on the dev machine; assume this stays true) desktop overlay:
a hairline strip docked to the screen edge that expands into a widget card on hover.
Single process, single STA thread running both the WinRT `DispatcherQueue` and WPF's
own message pump together (they coexist deliberately - see `Program.cs`).

Existing single-instance handling: a named `Mutex`
(`Local\DynamicEdge.SingleInstance.9F2C41A6`) in `Program.cs`. If a second instance
finds the mutex held, it just exits immediately - there is NO IPC hand-off to the
running instance yet (e.g. to tell it "show yourself" or forward a command). That gap
is explicitly commented as deferred in `Program.cs`.

Existing global hotkey: `IslandWindow.RegisterEscapeHotkey` tries a list of candidate
combos in order (`Alt+H`, `Ctrl+Alt+H`, `Win+Alt+H`, `Ctrl+Shift+Alt+H`) via
`RegisterHotKey`, because on real test hardware `Alt+H` alone was already claimed by
other installed software and `RegisterHotKey` fails silently (returns `false`, no
exception, no message) - this is a proven, not hypothetical, failure mode in this
codebase. Whichever candidate binds is exposed as `IslandWindow.BoundHotkeyLabel` and
already surfaced in the Settings window (`Settings/SettingsWindow.cs`, About and
Position pages).

Existing timer completion signal (`Timing/TimerContentWindow.OnTimerCompleted`): plays
`System.Media.SystemSounds.Exclamation` and forces the island to the Timer widget if
not already expanded - explicitly NOT a real Windows toast, with this comment already
in the code: "No packaged app identity here, so a full Action Center toast
(`ToastNotification` via `Windows.UI.Notifications`) needs either MSIX packaging or
manual AppUserModelID + COM activator registration - real work deferred rather than
half-implemented."

There is currently NO tray icon, NO fullscreen/game detection, and NO run-at-login.
The app has no installer and is launched as a plain unpackaged `DynamicEdge.exe`.

The existing `Settings/SettingsWindow.cs` has three real sections (Position & Docking,
Interaction & Physics, About & Shortcuts) each built from a shared `Card(title,
description, control)` helper, plus custom-drawn `Toggle` and `NumericSlider` controls
(no WPF `Slider`/`CheckBox` chrome is used anywhere in this app - everything is
hand-drawn to match a specific dark visual language). Whatever settings you propose
should follow this same pattern, not introduce WPF stock controls.

# THE PROBLEM

Design the remaining OS-integration surface, as four related but separable pieces:

## 1. System tray icon

A `NotifyIcon`-equivalent with a right-click context menu: Show/Hide island, Settings,
Exit. Decide between `System.Windows.Forms.NotifyIcon` (via `UseWindowsForms=true` in
the csproj - a framework reference, not a NuGet package, so it doesn't violate "justify
every third-party dependency") versus raw `Shell_NotifyIconW`/`NOTIFYICONDATA`
P/Invoke. State a clear recommendation given this is a WPF app that already has zero
WinForms dependency today - is pulling in the WinForms framework reference for ONE
control worth it over ~40 lines of raw shell interop this codebase already has plenty
of precedent for (see `Interop/Win32.cs`)? Specify the actual icon asset needs
(multi-resolution `.ico` for DPI correctness, referenced from where in a project that
currently has no `Assets/` folder at all).

## 2. Run at login

Registry `HKCU\...\Run` key vs. Task Scheduler. This app runs unpackaged with
`asInvoker` execution level (see `app.manifest`) - confirm which mechanism actually
works reliably for an unpackaged, non-elevated exe on Windows 10 19045, and what
happens to it across a `dotnet publish` self-contained rebuild (does the Run key need
to point at a path that survives updates?). Specify the exact registry value name/type
and where in Settings this toggle belongs (there is no natural existing section for it
- decide whether it's a new card in an existing page or warrants a new page).

## 3. Fullscreen / game detection

`SHQueryUserNotificationState` polling (already imported as a concept in this
project's own planning notes, not yet implemented) to detect exclusive fullscreen
video/games and suppress the island - both the hover-to-expand behavior AND the
ambient "Live Activity" glow (see `IslandWindow.RefreshAmbientGlow` - a pulsing rim
light on the collapsed hairline when media plays or a timer runs in the background,
already implemented and working). Specify: polling interval, exactly which
`QUERY_USER_NOTIFICATION_STATE` values should trigger suppression, and precisely what
"suppressed" means for a window that is ALREADY largely click-through when idle - does
suppression need to do anything beyond skip the hover-poll's dwell-timer arm, or does
full-screen exclusive mode already make the topmost overlay a non-issue by virtue of
DWM's own exclusive-fullscreen handling? Investigate and state which is actually true
on Windows 10 19045 rather than assuming.

## 4. Native toast notifications

Revisit the deferred toast-notification gap for timer completion. Given this app is
unpackaged (no MSIX, no package identity), lay out the ACTUAL steps to get a real
Action Center toast working: manual `AppUserModelID` registration (`SetCurrentProcessExplicitAppUserModelID`),
a COM `INotificationActivationCallback` registration in the registry pointing back at
this exe, and whichever WinRT toast API actually works from that setup on Windows 10
19045 specifically (not 11). If this turns out to be disproportionately complex versus
the current "system sound + force the island open" fallback, say so plainly and
recommend staying with the current approach rather than a half-implementation - but
back that recommendation with the actual complexity you find, not an assumption.

# WHAT YOUR PLAN MUST ANSWER

For EACH of the four pieces above: exact APIs/P/Invoke signatures, where the new code
lives (propose file paths consistent with the existing `Services/`-less, feature-folder
layout - e.g. `Interop/Win32.cs` already holds every raw P/Invoke this app uses),
whether it needs a new `SettingsService` property, and how it's surfaced in
`SettingsWindow` (which page, using the existing `Card`/`Toggle` helpers).

Also answer: does the tray icon's existence change anything about the "no IPC hand-off
between instances" gap noted above? (A tray icon implies the app can already be
running invisibly; a second launch attempt while it's tray-only should probably signal
the running instance to show itself, not just silently exit as it does today.) If so,
sketch the minimal named-pipe or window-message hand-off needed - do not over-build a
general RPC mechanism for what is a single boolean signal.

# RULES

- Use real API names and exact P/Invoke signatures/constants. Mark anything you are not
  certain behaves identically on Windows 10 build 19045 (vs. 11) as `[VERIFY]` with a
  stated fallback.
- Decide, don't menu, except where this document explicitly asks you to compare two
  options (tray icon mechanism) - even there, end with one clear recommendation.
- No full implementations. Snippets under ~20 lines only where a precise signature is
  clearer as code than prose.
- Target .NET 7 (`net7.0-windows10.0.19041.0`), matching the existing project - do not
  assume .NET 8 is available.
