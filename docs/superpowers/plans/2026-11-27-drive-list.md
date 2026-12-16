# Drive List (Redesign Direction A, Part 1) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A build you can try: left navigation, and a Drives page that lists every drive letter with problems first.

**Architecture:** A pure model (`DriveListModel`) turns a mount's state into group, words and actions. A painted, focusable `DriveRow` shows it. The pill bar becomes a left column, today's master-detail page becomes "Accounts", and every other page is reused unchanged.

**Tech Stack:** C#, .NET 10 WinForms, xUnit. No new packages.

**Spec:** `docs/design/redesign/redesign.md` (Direction A), mockup `docs/design/redesign/mockups/a-drive-list.html` / `.png`.

## Global Constraints

- Base branch: `fix/ui-audit-bugs` (`bac4b02`, 574 tests pass). New branch: `feat/drive-list`, in its own worktree.
- `feat/drive-list` does not merge into `release/1.1` until `fix/ui-audit-bugs` has had its own review. No push.
- `feat/hard-delete` is not part of this build.
- Colours come only from `UI/Theme.cs`. Do not copy the mockup's hex values. Any new text/background pair goes into `ThemeContrastTests` at 4.5:1.
- New controls join live theme switching: every colour set on a control is a `Theme` value listed in `Theme.SnapshotAll()`, and painted controls read `Theme` at paint time.
- `Label`, `LinkLabel` and `Button` that show user names set `UseMnemonic = false`; painted text uses `TextFormatFlags.NoPrefix`.
- Painted heights come from font line heights, as in `MountRow.HeightFor`, never fixed pixel bands.
- Left column width `LayoutMetrics.NavWidth = 168`. `LayoutMetrics.WindowClientWidth` becomes `NavWidth + 1120` (1288), so the existing pages keep their 1096 px content width.
- Existing actions keep their confirmations and the pending-uploads guard: call the existing `MountAsync`, `UnmountAsync`, `EditMountAsync`, `RemoveMountAsync`, `OpenDrive`, `OpenTransferDialog`.
- Run `graphify query` before searching source, and `graphify update .` after code changes.
- Test command: `dotnet test tests/RcloneMount.Tests --nologo -v q`

## Review Focus

1. A state change moves the focused row to another group during a refresh. Focus stays on that row.
2. The filter hides the focused or tab-stop row. The first visible row takes the tab stop; nothing matching shows "No drives match".
3. "Reconnect now" while uploads are pending and the user cancels the prompt. The drive stays mounted and no second mount starts.
4. Zero drives with zero accounts, zero drives with accounts, and rclone not installed. Each shows one next step, and no button that can only fail.
5. Very long remote names and paths, `&` in names, and 150 % scaling. Text ellipsizes and never overlaps the buttons.

## Not in this build

Transfers page redesign (part 2), nav icons, throughput in the nav column, failure reason text and retry count on rows, a "Later" button on the Google key notice, Accounts page restyle.

---

### Task 1: Drive state model

**Files:**
- Create: `src/RcloneMount/UI/DriveListModel.cs`
- Test: `tests/RcloneMount.Tests/DriveListModelTests.cs`

**Interfaces:**
- Consumes: `Mount` (`AutoMount`, `MountFailed`, `RemoteName`, `RemotePath`, `DriveLetter`), `MountRowStatus`.
- Produces:

```csharp
internal enum DriveGroup { NeedsAttention, Connected, NotConnected }
internal enum DriveTone { Good, Warn, Critical, Idle }
internal enum DriveAction { Open, Connect, Disconnect, Reconnect, TryAgain, Edit, Remove, More }
internal sealed record DriveState(DriveGroup Group, string Word, string Detail, DriveTone Tone,
    DriveAction Primary, DriveAction? Toggle);
internal static class DriveListModel
{
    static DriveState Describe(Mount m, MountRowStatus status, bool remoteLost, int uploadsPending, double bytesPerSecond);
    static string Title(Mount m);              // "remote / path", or "remote / whole drive"
    static string ActionText(DriveAction a);   // button and menu words
    static string Summary(IReadOnlyCollection<DriveState> all);
    static bool Matches(Mount m, string? query);   // letter, remote or path, ignoring case
    static DriveAction? ActionForKey(Keys keyData, DriveState state);
}
```

First matching row wins:

| Condition | Group | Word | Detail | Tone | Primary | Toggle |
|---|---|---|---|---|---|---|
| `Detached` | NeedsAttention | Not responding | uploads | Warn | Reconnect | Disconnect |
| `External` | Connected | Connected elsewhere | by another rclone program | Warn | Open | Disconnect |
| `Mounted` | Connected | Connected | "starts with Windows" if AutoMount, then uploads | Good | Open | Disconnect |
| `Stopped` and remoteLost | NeedsAttention | Remote missing | not in rclone configuration | Warn | Edit | none |
| `Stopped` and MountFailed | NeedsAttention | Couldn't connect | see Log | Critical | TryAgain | Connect |
| `Stopped` | NotConnected | Off | "starts with Windows" or "you connect it when you need it" | Idle | Connect | Connect |

Uploads text: `1 upload waiting` / `N uploads waiting`; add `, <rate>` (`RcloneStatsPoller.FormatRate`) only when `Mounted` and the rate is at least 1024. Detail parts join with ` · `.
Action text: `Open`, `Connect`, `Disconnect`, `Reconnect now`, `Try again`, `Edit drive…`, `Remove drive…`, `More`.
Keys: Enter → Primary; Space → Toggle; Delete → Remove; Apps and Shift+F10 → More; anything else → null.

- [ ] **Step 1: Write the failing tests**
  - `Describe_MatchesTheTable` (Theory, one case per row): asserts Group, Word, Tone, Primary, Toggle.
  - `DetachedBeatsFailedAndLost`: `Detached`, `MountFailed`, remoteLost → `Not responding`.
  - `Uploads_AreCountedAndRated`: Mounted, AutoMount, 2 pending, 1048576 B/s → Detail starts `starts with Windows · 2 uploads waiting, `; Detached with 1 pending → `1 upload waiting` and no rate; Stopped with pending → no "upload".
  - `Title_SaysWholeDrive_ForAnEmptyPath`.
  - `Summary_CountsConnectedAndAttention`: 2 connected, 2 attention, 2 off → `2 of 6 connected · 2 need attention`; 1 attention → `1 needs attention`; none → no ` · ` part.
  - `Matches_Letter_Remote_AndPath` including a blank query matching all.
  - `Keys_MapToActions`: all five keys, `Keys.A` → null, Space on a lost remote → null.
- [ ] **Step 2: Run tests, expect compile failure** (`DriveListModel` missing)
- [ ] **Step 3: Implement the model**
- [ ] **Step 4: Run tests, expect all pass**
- [ ] **Step 5: Commit** `feat: add the drive list state model`

### Task 2: DriveRow control

**Files:**
- Create: `src/RcloneMount/UI/DriveRow.cs`
- Test: `tests/RcloneMount.Tests/DriveRowTests.cs`
- Modify: `tests/RcloneMount.Tests/ThemeContrastTests.cs` (only if a new colour pair appears)

**Interfaces:**
- Consumes: Task 1; `NavButton`, `Drawing.FocusRing`, `Drawing.RoundedRect`, `ProviderVisuals.DrawBadge`.
- Produces:

```csharp
internal sealed class DriveRow : UserControl
{
    Mount Mount { get; }
    DriveState State { get; }
    event EventHandler<DriveAction>? ActionRequested;   // never raises More
    event EventHandler? MenuRequested;                  // the ⋯ button, Menu key, Shift+F10, right-click
    Button PrimaryButton { get; }
    Button MoreButton { get; }
    void Bind(Mount mount, MountRowStatus status, bool remoteLost, RcloneRemote? remote);
    void UpdateStats(double bytesPerSecond, int uploadsPending);
    void UpdateSpace(long totalBytes, long usedBytes);
}
```

Layout, left to right: letter tile (Segoe UI Semibold, tinted by tone, small provider badge in its corner), title over status line (word in the tone colour, detail in `TextSecondary`), free space text `X free of Y` with a bar (Mounted only, hidden when the row is too narrow), primary button, `⋯` button. 2 px focus ring when the row has focus.

Behaviour: stats are cleared when rebound to `Stopped`, as in `MountRow.Bind`. `AccessibleRole.ListItem`; `AccessibleName` = `"<letter> <title>, <word>, <detail>"`; selected-state accessible object as in `RemoteRow`. The buttons have `TabStop = false` (keys cover them) and an `AccessibleName` of `"<action> <letter>"`. `IsInputKey` claims Enter, Space, Delete, Apps, Up, Down, Home, End. Double-click raises the primary action.

- [ ] **Step 1: Write the failing tests** (STA helper as in `UiTextTests`)
  - `Bind_ShowsThePrimaryAction`: stopped failed mount → `PrimaryButton.Text == "Try again"`.
  - `Keys_RaiseActions`: send Enter, Space, Delete to a mounted row → Open, Disconnect, Remove; Apps → `MenuRequested` once and no `ActionRequested`.
  - `AccessibleName_SaysStatusInWords`: contains letter, `Connected`, `2 uploads waiting` after `UpdateStats(0, 2)`.
  - `Rebind_ToStopped_DropsUploads`.
  - `NarrowAndLongNames_NeverOverlapButtons`: width 500, 200-character remote name containing `&`; every painted text rectangle has `Right <= PrimaryButton.Left`. Expose the rectangles as `internal static LayoutText(...)`, as `MountRow` does.
- [ ] **Step 2: Run tests, expect failure**
- [ ] **Step 3: Implement `DriveRow`**
- [ ] **Step 4: Run tests, expect all pass**
- [ ] **Step 5: Commit** `feat: add the drive row`

### Task 3: Left navigation and the Drives page

**Files:**
- Create: `src/RcloneMount/MainForm.Navigation.cs`, `src/RcloneMount/MainForm.DrivesPage.cs`
- Modify: `src/RcloneMount/MainForm.cs` (constructor: pill bar → left column, add the Drives page; `MakePillTab` sizes for the column; theme/double-buffer calls), `src/RcloneMount/MainForm.MountsTab.cs` (`DoRefreshMountList` also calls `RefreshDrives`), `src/RcloneMount/MainForm.Stats.cs` (`ApplyPerMountStats` also feeds `DriveRow`s), `src/RcloneMount/UI/LayoutMetrics.cs`
- Test: `tests/RcloneMount.Tests/DrivesPageTests.cs`

**Interfaces:**
- Consumes: Tasks 1 and 2.
- Produces:

```csharp
internal enum AppPage { Drives, Transfers, Jobs, Accounts, Log, Settings, About }
void ShowPage(AppPage page);                       // keeps today's side effects: ScrollLogToEnd, RefreshBackupsList
void BuildDrivesPage(Panel page);
void RefreshDrives();                              // returns at once when the page was never built (test shells)
Task RunDriveActionAsync(Mount m, DriveAction a);
// fields: FlowLayoutPanel driveList; TextBox driveFilter; Label driveSummary; Button addDriveBtn
```

Navigation: brand at top; Drives, Transfers, Jobs, Accounts; then Log, Settings, About at the bottom. Drives opens first. Items are the existing `MakePillTab`/`SetPillActive` buttons stacked vertically, so keyboard focus and "Current tab" stay as they are. Status strip and Quit button stay at the bottom.

Page: header `Drives` with summary; filter box (`Filter drives`) and `+ Add drive` (calls `BtnAddMount_Click`); one scrolling top-down list with group headers `Needs attention  N`, `Connected  N`, `Not connected  N`, empty groups hidden, rows ordered by drive letter inside a group. Rows are reused by `Mount.Id` and moved with `SetChildIndex`, never recreated on refresh. One tab stop for the list; Up/Down/Home/End move between visible rows (pattern: `RailRow_KeyDown`).

Actions: Open → `OpenDrive`; Connect, TryAgain → `MountAsync`; Disconnect → `UnmountAsync`; Edit → `EditMountAsync`; Remove → `RemoveMountAsync`; Reconnect → `UnmountAsync`, then `MountAsync` only if `mountService.IsMounted(m)` is false afterwards.

⋯ menu (`ContextMenuStrip`): the Toggle action; `Edit drive…`; separator; `Copy from here…`, `Sync from here…`, `Move from here…`, `Check against… (read-only)`, `Bisync with… (two-way)`; separator; `Show account` (sets `selectedRemoteName`, `ShowPage(Accounts)`, repaints); `Show log`; separator; `Remove drive…`. An item whose action is unavailable is left out.

- [ ] **Step 1: Write the failing tests** (add `BuildDrivesPage` to a `Shell()` form; make `Shell`, `Set`, `Get`, `Call` in `UiTextTests` `internal static` and reuse them)
  - `Drives_AreGrouped_ProblemsFirst`: one failed, one off mount → headers in order `Needs attention`, `Not connected`; no `Connected` header.
  - `ARowThatChangesGroup_IsTheSameControl_AndKeepsFocus`: hosted on a shown off-screen form; set `MountFailed`, refresh; same reference, still `Focused`.
  - `Filter_HidesRows_AndMovesTheTabStop`; no match → a visible label `No drives match`.
  - `Arrows_MoveBetweenVisibleRows_SkippingHeaders`.
  - `Reconnect_WhenStillMounted_DoesNotMountAgain` (use `CliMountTests.PretendMounted`; cancel path must start no second process).
  - `EveryPage_HasANavItem_AndShowPageMarksOne`.
- [ ] **Step 2: Run tests, expect failure**
- [ ] **Step 3: Implement navigation and page**
- [ ] **Step 4: Run the whole suite, expect all pass.** Fix any existing test broken by the new window width by correcting the layout, not the assertion.
- [ ] **Step 5: Commit** `feat: replace the tabs with a side bar and add the Drives page`

### Task 4: First run, shortcuts, attention count, Google key notice

**Files:**
- Modify: `src/RcloneMount/MainForm.DrivesPage.cs`, `src/RcloneMount/MainForm.Navigation.cs`
- Test: `tests/RcloneMount.Tests/DrivesPageTests.cs`

**Interfaces:**
- Consumes: Task 3; `RcloneRemote.UsesSharedGoogleClientId`, `BtnAddRemote_Click`.
- Produces: `ProcessCmdKey` override handling the shortcuts below.

- Empty states, in order: no rclone → `Install or locate rclone to add a drive.` + `Open Settings`; no accounts → `Add your first account. Then choose a drive letter for it.` + `Add your first account`; accounts but no drives → `No drives yet.` + `Add drive`. `+ Add drive` is disabled in the first two.
- Shortcuts: Ctrl+1…6 → Drives, Transfers, Jobs, Accounts, Log, Settings; Ctrl+N → add drive (Drives page, only when enabled); Ctrl+F → focus the filter.
- Drives nav item shows `Drives · N` when N drives need attention, with `AccessibleName` `Drives, N need attention`.
- Notice: when a listed drive's remote uses the shared Google client_id, one line on the Drives page, `<name> uses rclone's shared Google key, which stops working in 2026.` with the link `Show me how` (same URLs as `clientIdWarning`), colours as that banner.

- [ ] **Step 1: Write the failing tests:** `EmptyState_OffersTheNextStep` (Theory over the three states: message, button text, `addDriveBtn.Enabled`); `Shortcuts_OpenPages` (Theory); `NavCount_FollowsAttention` (0 → `Drives`); `GoogleNotice_ShowsOnlyForASharedKey`.
- [ ] **Step 2: Run tests, expect failure**
- [ ] **Step 3: Implement**
- [ ] **Step 4: Run the whole suite, expect all pass**
- [ ] **Step 5: Commit** `feat: guide the first drive and add keyboard shortcuts`

### Task 6: New app icon (run before Task 5)

Chosen by the user on 2026-11-27: concept 4, "Transfer cloud", violet.

**Files:**
- Modify: `scripts/generate-app-icon.ps1`, `src/RcloneMount/app.ico` (regenerated), `src/RcloneMount/UI/AppIcon.cs`, `src/RcloneMount/RcloneMount.csproj`
- Add to git: `docs/design/icon/colours/4-transfer-violet.svg`, `docs/design/icon/colours/4-transfer-violet-small.svg` (copy from the main checkout, where they are untracked)
- Test: `tests/RcloneMount.Tests/AppIconTests.cs`

**Interfaces:**
- Produces: `AppIcon.Get()` unchanged for callers.

The two SVG files are the design: draw their exact shapes and colours with GDI+ in the script (no new tool). Frames of 24 px and under use the `-small` drawing (16 unit box); larger frames use the 512 unit drawing. Keep the script's list of frame sizes. Replace the hand-drawn fallback `AppIcon.Build` with `app.ico` embedded as a resource, so the design lives in one place.

- [ ] **Step 1: Write the failing tests:** `EmbeddedIcon_Loads` (the resource opens as an `Icon`); `IconFrames_AreVioletWithAWhiteCloud` (at 256 px: a pixel inside the tile near the top edge has blue > red > green; the cloud pixel at 25 %, 60 % is white).
- [ ] **Step 2: Run tests, expect failure**
- [ ] **Step 3: Rewrite the drawing, run the script, wire the resource**
- [ ] **Step 4: Run the whole suite, expect all pass. Save a PNG strip of all frame sizes and look at it against the SVGs.**
- [ ] **Step 5: Commit** `feat: use the violet transfer cloud icon`

### Task 5: Trial build

**Files:**
- Modify: `CHANGELOG.md`, `docs/MANUAL-CHECKS.md`, `docs/WORKLOG.md`

- [ ] **Step 1: Render the new window off screen** with made-up data in light and dark, at 100 %, using a throwaway harness outside the repo (redirect settings as `TestIsolation` does; never run `Load`). Compare against `a-drive-list.png`; fix overlaps and clipped text. Save PNGs to `docs/design/redesign/trial/`.
- [ ] **Step 2: Add manual checks:** each row state, every key, the ⋯ menu, Narrator on one row, theme switch while open, 150 % scaling, and Reconnect with pending uploads.
- [ ] **Step 3: `dotnet build src/RcloneMount -c Release`**, expect 0 errors. Report the full path of `RcloneMount.exe`.
- [ ] **Step 4: Update CHANGELOG and WORKLOG; run `graphify update .`; commit** `docs: note the drive list trial build`
- [ ] **Step 5: Hand over.** Tell the user: exit the installed RcloneMount first (a second copy only brings the first to the front), and the trial uses the real settings, so auto-mount drives will connect.
