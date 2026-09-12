# Continuous improvement log

Baseline: .NET 10 WPF tray audio switcher. Existing profile, native audio, and headset changes were already present and are being preserved. Initial Debug build passed with no warnings. Dashboard and settings inspected through the running Windows UI.

## Prioritized backlog

1. Complete shortcut-capture verification: registration suspension, inline invalid/conflicting shortcut feedback, explicit confirm/cancel, and keyboard navigation. Code builds; four new tests await a runnable environment.
2. Review startup/tray recovery, actual active-profile status, headset re-enable behavior, and shutdown cleanup. Normal first launch currently starts hidden; disabling and re-enabling headset switching retains its published state; tray checkmarks currently show the last selected profile even after external device changes.
3. Broader review: theme contrast, smaller windows/long device labels, overlay lifetime/DPI behavior, and installer rollback. Prioritize product defects over cosmetic changes.

## Verification

- Baseline `dotnet build YeneSound.csproj --no-restore`: passed, 0 warnings/errors.
- Release and UI fixture builds pass with no warnings/errors. There is no separately configured lint command; compiler checks and `git diff --check` pass.
- Last completed local behavioral run: 34 checks passed, including a read-only Windows notification registration/enumeration check. Test settings stay in isolated directories.
- The first completed UI round rebuilt Debug and relaunched the real dashboard: 10 outputs, 4 inputs, original active devices and saved preferences preserved. Temporary UI fixture processes were stopped.
- September 12: Release and UI fixture compilation passed after shortcut changes, but Windows Smart App Control blocked the new unsigned YeneSound.dll before any of the expanded 38 runtime checks could execute (0x800711C7; Code Integrity 3077). Confirmed on retry. This is an execution-policy block, not a passing test result. User authorized setting up a supported signing/test environment; Windows CI is being configured in the existing repository. Local interactive verification remains pending.
- Packaging regression suite: 4/4 passed using isolated temporary directories and simulated publish/archive outcomes.

## Completed

- Fixed per-device shortcut creation passing no target into validation.
- Hardened settings normalization for null collection entries, invalid enum values, empty device IDs, duplicate modifier combinations, and deleted profile references. Preserve legacy preferences and avoid restoring cycle shortcuts over existing assignments.
- Failed reads no longer trigger malformed-file replacement; temporary save files are cleaned up after failures.
- Added a dependency-free regression executable: `dotnet run --project Tests/YeneSound.RegressionTests.csproj -c Release`. First 8 checks pass. Release compilation also passed.
- Restored Windows endpoint notifications, with a polling fallback if registration fails. Device changes refresh the tray without repeatedly re-registering global hotkeys.
- Cached immutable snapshots, including empty lists; missing-device lookups no longer enumerate Windows endpoints repeatedly. Serialize refreshes, coalesce event bursts, and retain notifications during enumeration.
- Audio refresh: 14 automated regression checks plus a read-only native Windows enumeration/registration check pass (15 total). Real machine exposes 10 outputs and 4 inputs. Hardware unplug/replug was not performed.
- Added keyboard settings access (Ctrl+,), an explicit close control, Escape dismissal, focus trapping/restoration, animation continuity, reduced-motion support, accessible list names, and actionable empty states with F5 refresh. Interactive keyboard, empty/connected, and drawer visual checks passed. Fixed disabled-list background and close-icon regressions found during that review.
- Added isolated UI fixture configuration (`dotnet run --project Tests/YeneSound.RegressionTests.csproj -c UiFixture`); F6 simulates connect/disconnect without altering system audio or user mappings.
- Improved device picker: filter-specific title, useful empty guidance, Refresh/F5, Enter/Escape, double-click, preselected mappings, dynamic arrivals/removals, and disabled confirmation plus focus recovery when a selection disappears. The live picker connect/disconnect scenario passed in the fixture.
- Preserved profile name editors during device refresh; only mapping labels update. Verified an in-progress name and its keyboard focus survived simulated device removal. Added accessible labels for profile actions, corrected remove glyphs, capped new profile-name input, and made profile deletion require explicit confirmation.
- Verified the complete per-device shortcut flow through the real UI: selected output, captured Ctrl+Alt+F8, confirmed, and checked the isolated JSON contains SetOutputDevice with the selected GUID. No user mappings were altered.
- Fixed tooltip contrast and removed a hard-coded dark picker hover color so these surfaces follow the app theme.
- Moved dashboard, hotkey, voice, and profile switching to an STA worker; serialized single-device/profile/cycle operations. Queued operations check disposal before applying, and cycle failures carry their own message. Profile persistence stays on the caller's UI context, with a separate warning when audio changes but settings cannot be saved. Stopped hotkey reload timers during shutdown.
- Added 9 regression checks for asynchronous execution, ordering, rapid cycles, rollback refresh, empty-state failures, disposal, busy profiles, persistence errors, and caller context (24 checks total, all pass). Inspected the real UI in the slow-switch fixture: switching feedback renders during native work; success/error status and restored device controls were verified. No system audio was changed by these tests.
- Fixed hold-to-talk key release discarding a successful final result. Normal release now stops recognition and accepts its result; cancellation, disabling voice, or shutdown discards it. Speech setup and recognition honor cancellation, dispose their session, and can recover after a failed attempt. Added 10 tests covering release/setup timing, stop/completion races, cancellation, disposal, concurrent holds, status feedback, and retry (34 total, all pass). These tests use fake recognition sessions; real microphone recognition was not exercised.
- Packaging now stops immediately on publish failure or a missing executable, validates the staging deletion path, and finishes a temporary ZIP before replacing the previous release. Four tests verify both publish failures preserve staging, archive failure preserves the previous ZIP and cleans partial output, and success contains the expected application/installer files.
