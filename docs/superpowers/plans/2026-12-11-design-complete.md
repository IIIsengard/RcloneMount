# Finish the Redesign Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan task-by-task, test-first (superpowers:test-driven-development). Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Finish every remaining change from the redesign proposal: Direction A's side bar and Transfers page, mockup B's Accounts page and Add drive panel, and the open quick wins.

**Architecture:** Keep A's left side bar and Drives list. Reuse `DriveListModel` and `DriveRow` for account tiles, and keep `AddMountForm`'s contract while it changes shape. No new services unless a task names one.

**Tech Stack:** C#, .NET 10 WinForms, xUnit. No new packages.

**Spec:** `docs/design/redesign/redesign.md`, mockups `docs/design/redesign/mockups/a-drive-list.png` and `b-accounts-tiles.png`. The mockups give layout and words.

## Global Constraints

- Base `release/1.1` (`b6b013d`), branch `feat/design-complete`. No push, no release, no merge into `release/1.1`.
- Never launch the app and never start a real rclone: the user is running it with their drives mounted. Check visuals with off-screen `DrawToBitmap` on redirected data folders, as the tests do.
- Colours come only from `UI/Theme.cs`; do not copy mockup hex values. Every new text/background pair goes into `ThemeContrastTests` at 4.5:1.
- New controls join live theme switching (`Theme` values listed in `Theme.SnapshotAll()`; painted controls read `Theme` at paint time).
- Text showing user names: `UseMnemonic = false`, or `TextFormatFlags.NoPrefix` when painted. Long names ellipsize.
- Every control is reachable by keyboard, has a visible focus mark and an accessible name that says in words what colour says.
- Heights come from font line heights, not fixed pixel bands. Nothing clips at 150 %.
- Existing actions keep their confirmations and the pending-uploads guard (`MountAsync`, `UnmountAsync`, `EditMountAsync`, `RemoveMountAsync`, `OpenDrive`, `OpenTransferDialog`).
- Icons use `UI/Glyphs.cs` (Task 0). No icon files.
- Test: `dotnet test tests/RcloneMount.Tests --nologo -v q`. Run `graphify query` before searching source.
- Out of scope: C's tray panel, Mica/animation, a schedule picker, plain names for rclone's raw fields in Add account.

## Review Focus

1. Editing an existing drive whose cache mode is `minimal`, or has custom advanced values: saving without touching them keeps them.
2. A refresh while a tile, row or card has focus: focus stays on the same item.
3. Failure text from rclone containing a token, password or very long line: redacted and truncated before it is shown.
4. No accounts, no jobs, no transfers, rclone missing: one next step shown, no button that can only fail.
5. Theme switch while the Add drive panel or a menu is open: no unreadable text.

---

### Task 0: Icon helper (controller)

**Files:** Create `src/RcloneMount/UI/Glyphs.cs`; test `tests/RcloneMount.Tests/GlyphsTests.cs`.

**Produces:** `internal static class Glyphs` with `string` constants `Drive, Transfers, Jobs, Account, Log, Settings, About, Add, Refresh, More, Open, Power, Retry, Edit, Remove, Folder, Close, Search, Terminal, Config`, and `static Font Font(float points)` returning Segoe Fluent Icons, or Segoe MDL2 Assets when that family is missing.

## Wave 1 (parallel, one worktree each)

### Task 1: Drives page details (A)

**Files:** `Models/Mount.cs`, `UI/DriveListModel.cs`, `UI/DriveRow.cs`, `MainForm.DrivesPage.cs`, `MainForm.MountOps.cs`, `MainForm.Tray.cs`, `Services/AppSettings.cs`; create `UI/ThemedMenuRenderer.cs`.

- [ ] `Mount.FailureReason` (`string?`) and `Mount.RetryAttempt` (`int`), both `[JsonIgnore]`, set where `MountFailed` is set and in `RetryLoopAsync`, cleared on success.
- [ ] Detail text: "Couldn't connect" shows the reason (one line, redacted with the diagnostic bundle's redaction, 90 characters at most; "see Log" when none). "Not responding" shows "reconnecting, try N" while retrying. Retries have no maximum, so no "of 5".
- [ ] Google key notice gets "Later": `AppSettings` stores the time, and the notice stays hidden for 7 days.
- [ ] Drive menu: `Glyphs` icons, "Remove drive…" in the critical colour, "Show rclone output" opens that drive's output when there is one.
- [ ] `ThemedMenuRenderer` themes the drive menu and the tray menu in light and dark.
- [ ] Tray icon shows an amber dot while any drive is in `NeedsAttention`, and goes back after.

### Task 2: Transfers and Jobs (A, mockup screen 2)

**Files:** `MainForm.Transfers.cs`, `UI/QueueRow.cs`, `UI/JobRow.cs`, `UI/MountRow.Active.cs`, `Services/JobQueueService.cs`.

- [ ] Header "Transfers" with the line "N running · N waiting · N failed today", a segmented All / Running / Failed / Finished filter, and "New transfer" (opens the transfer dialog).
- [ ] Sections "Needs attention" (failed, first), "Now", "Today" (columns Time, File, Drive or job, Size, Result, from `TransferHistoryService`).
- [ ] Failed card: Retry and Details (full error), the error line in the critical colour.
- [ ] Running card: files done of total when known; "started by its schedule" when it was (new flag on the run).
- [ ] A file being read from a drive offers "Keep a copy on this PC…" (transfer dialog, Copy, that file as source).
- [ ] Jobs page: "failed" in the critical colour with an icon.
- [ ] Expose `int FailedTodayCount` on `MainForm` and `event`/callback `TransfersChanged`, for the side bar.

### Task 3: Add drive side panel (B, screen 2)

**Files:** `UI/AddMountForm.cs`, `Services/RcloneConfigService.cs` (folder listing); create `UI/RemoteFolderDialog.cs`.

- [ ] Same constructor use and result for callers. The form is borderless, as tall as the owner's client area, on its right edge; Esc and ✕ cancel; focus starts in Folder.
- [ ] Fields and copy as the mockup: "Folder" + "Browse…", "Drive letter" ("Only free letters are listed."), "Keep files on this PC" (No = `off`, Only changes = `writes`, Files you open = `full`; new drives default `full`), "Connect when Windows starts" (new drives default on), "Advanced" holding every other existing field, buttons "Add drive" ("Save" when editing) and "Cancel".
- [ ] A stored `minimal` shows no segment selected and is kept unless the user picks one.
- [ ] Browse lists folders with `rclone lsjson --dirs-only`, one level at a time, with a loading line, an error line and Cancel. It never blocks the UI thread.

## Wave 2 (parallel, after wave 1 is merged)

### Task 4: Accounts page (B, screen 1)

**Files:** `MainForm.MountsTab.cs`, `UI/RemoteRow.cs`, `UI/DriveRow.cs` (tile layout), `MainForm.RemoteOps.cs`; delete `UI/MountRow.cs` if nothing else uses it.

- [ ] Rail: "Accounts" + "Add account" button, "Filter accounts", rows that say the state in words and colour ("3 drives · 1 not responding", "1 drive connected", "1 drive · couldn't connect", "No drives · used by 1 job", "1 drive · off"). Refresh, rclone config and terminal stay in the footer as icon buttons.
- [ ] Header: badge, name, "<service> · N drives · N jobs use it", buttons "Add drive" (primary), "Test connection", "Edit", "⋯" (Reconnect when OAuth, Duplicate, Remove…).
- [ ] "Drives" heading with "N of M connected", then wrapping tiles. A tile is `DriveRow` in a tile layout: same state from `DriveListModel`, same keys, same ⋯ menu, with a capacity bar when space is known.
- [ ] "Used by jobs" (jobs whose source or destination is the account): name, what it does and when, current state; opens the Jobs page. Hidden when none.
- [ ] "Account settings" disclosure ("Stored in rclone.conf"), collapsed on each account change; secrets stay filtered as today.

### Task 5: Side bar (A)

**Files:** `MainForm.Navigation.cs`, `MainForm.cs` (item painting, status bar), `UI/NavButton.cs`, `UI/LayoutMetrics.cs`.

- [ ] Each item has a `Glyphs` icon. Right-aligned badge: Drives = attention count in warning colours, else total; Transfers = "N failed" in critical colours when N > 0; Jobs and Accounts = totals.
- [ ] Download and upload speed at the bottom of the side bar, and removed from the status bar.
- [ ] Ctrl+Tab and Ctrl+Shift+Tab move between pages.
- [ ] Everything fits at the window's minimum height at 100 % and 150 %.

### Task 6: Quick wins left

**Files:** `UI/ToggleButton.cs`, `MainForm.SettingsTab.cs`, `MainForm.Theme.cs`, `UI/ChooseProviderForm.cs`, `UI/FilterEditorDialog.cs`, `UI/ProviderVisuals.cs`, `UI/TransferDialog.cs`.

- [ ] Toggles look like switches and say "On"/"Off"; the label is "Check for updates at startup"; `ApplyEnabledStyling` does not repaint their state.
- [ ] Choose service: Google Drive, OneDrive, Dropbox first; nothing preselected; OK disabled until one is.
- [ ] Filters dialog: help label does not overlap the box. Dark mode: AWS logo readable, empty boxes do not look disabled, no white scrollbar.
- [ ] Transfer dialog: destination does not default to the source account.

## Wave 3 (after wave 2 is merged)

### Task 7: One word, then verify

- [ ] On screen, the saved cloud login is "account" and the lettered thing is "drive". No "service", "remote" or "mount" in labels, buttons, dialogs or accessible names, except rclone's own terms in the terminal, rclone config and error text. Update the tests that assert old words.
- [ ] `CHANGELOG.md` under `[Unreleased]`; `docs/MANUAL-CHECKS.md` gets checks for each new screen.
- [ ] Off-screen renders of Drives, Accounts, Transfers and the Add drive panel in light and dark, compared with the mockups; differences fixed or listed.
- [ ] Full tests, `dotnet build -c Release` with 0 warnings, `graphify update .`, whole-branch review.
