# Permanent Delete Per Job Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A per-job checkbox that makes Copy, Sync and Move delete for good instead of using the service's recycle bin.

**Architecture:** One pure policy class turns (operation, remotes, current remote list) into the sides that delete and the rclone flags they need. The saved job stores only the choice. The flags are worked out again just before every run, from the remote list read at that moment.

**Tech Stack:** C#, .NET 10, WinForms, xUnit, rclone 1.76.0.

**Spec:** [docs/superpowers/specs/2026-11-26-hard-delete-design.md](../specs/2026-11-26-hard-delete-design.md)

## Global Constraints

- Checkbox text, exactly: `Delete permanently (skip the recycle bin)`. Off by default.
- `--<type>-hard-delete`: mega, onedrive, b2, jottacloud, yandex, drime, quatrix, sugarsync.
- `--<type>-use-trash=false`: drive, pikpak.
- sftp and local are already permanent. Every other type has no option.
- Never pass these flags to check, cryptcheck or bisync.
- Sides that delete: Copy and Sync use the destination; Move uses source and destination.
- Never launch the app. Tests never touch the real `%AppData%`; real rclone only on temp folders.
- Working-copy files are CRLF. Build has 0 warnings; the whole suite passes after every task.
- Explore code with `graphify query` first; run `graphify update .` after code changes.
- Commit messages end `Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>`.

## Review Focus

1. Extra flags name another `--config`: the box is disabled and a run adds no flag and warns. (Tasks 1, 3)
2. A union of MEGA and Dropbox behind crypt: only the MEGA flag is added and Dropbox is named. (Task 1)
3. An underlying remote is renamed while the dialog is open: the tick stays. (Task 3)
4. Retry after the remote changed type: the earlier run's flags are not reused. (Task 2)
5. The remote list cannot be read but `--password-command` lets the run go on: no flag, one warning. (Task 2)

---

### Task 1: Which sides delete, and with which flags

**Files:**
- Create: `src/RcloneMount/Services/HardDeletePolicy.cs`
- Modify: `src/RcloneMount/Services/RcloneConfigService.cs` (`MissingBehind`, around lines 107-141)
- Test: `tests/RcloneMount.Tests/HardDeleteTests.cs` (create)

**Interfaces:**
- Produces:
  - `static IReadOnlyList<string?> RcloneConfigService.LeafTypes(string remote, IReadOnlyCollection<RcloneRemote> read, IReadOnlyCollection<string> flags)`: distinct backend types `remote` ends in; `null` means it cannot be determined.
  - `enum DeleteSupport { Option, AlreadyPermanent, None, Unknown }`
  - `sealed record DeleteSide(bool IsSource, string Remote, string? Type, DeleteSupport Support)`, one per side and leaf type.
  - `static bool HardDeletePolicy.Applies(TransferOperation op)`
  - `static IReadOnlyList<DeleteSide> HardDeletePolicy.Sides(TransferOperation op, string sourceRemote, string destRemote, IReadOnlyCollection<RcloneRemote> remotes, IReadOnlyCollection<string> flags, bool otherConfig)`
  - `static IReadOnlyList<string> HardDeletePolicy.Args(IReadOnlyList<DeleteSide> sides)`: distinct flags of the `Option` sides.
  - All are `internal`.

- [ ] **Step 1: Write the failing tests**
  - `Args_PerType`: theory over the ten types; a Sync to a remote of that type gives exactly the flag from Global Constraints.
  - `SftpAndLocal_AreAlreadyPermanent` and `Dropbox_HasNoOption`: no args; `Support` is `AlreadyPermanent` / `None`.
  - `Sides_FollowTheOperation`: mega source, drive destination. Copy and Sync give `["--drive-use-trash=false"]`; Move gives both flags; Check, CryptCheck and Bisync give no sides.
  - `Wrappers_UseTheTypeUnderneath`: crypt over alias over mega gives `--mega-hard-delete`. Crypt over a union of `m:` and `d:` (mega, dropbox) gives only the mega flag and one `None` side of type `dropbox`.
  - `LeafTypes_ReadsEverySpecForm`: `""` is `local`; `:mega:` and `:mega,user=x` are `mega`; `name,opt=1` resolves `name`; an alias of `C:/x` is `local`; an environment-defined remote uses its environment type.
  - `Undeterminable_IsUnknown`: missing remote, wrappers in a loop, wrapper with an empty target, `--crypt-remote` flag on a crypt, and `otherConfig: true` with a named remote all give `Unknown` and no args.
  - `RealRclone_AcceptsEveryFlag`: for each of the ten flags, `rclone copy <empty temp dir> <temp dir> <flag>` exits 0 (return early without rclone).
- [ ] **Step 2:** Run `dotnet test --nologo -v q --filter HardDeleteTests`. Expected: build fails, `HardDeletePolicy` does not exist.
- [ ] **Step 3:** Implement. Move the wrapper lookup now inside `MissingBehind` (type, key, flag override, environment, config value, item split) into one private helper that both methods use, so the two cannot disagree. `MissingBehind` keeps its behaviour.
- [ ] **Step 4:** Run the whole suite. Expected: PASS.
- [ ] **Step 5:** Commit `feat: work out which sides of a transfer can delete permanently`.

### Task 2: Save the choice and apply it at run time

**Files:**
- Modify: `src/RcloneMount/Models/TransferJob.cs`, `src/RcloneMount/Services/RcloneJobService.cs`, `src/RcloneMount/MainForm.Scheduler.cs` (`BuildSpecFromSaved`), `src/RcloneMount/MainForm.RemoteOps.cs` (`CheckRunRemotesAsync`, `UsesOtherConfig`)
- Test: `tests/RcloneMount.Tests/HardDeleteTests.cs`, `UiTextTests.cs` helpers (`RemoteShell`, `FakeRclone`)

**Interfaces:**
- Consumes: Task 1.
- Produces: `bool TransferJob.HardDelete`; `bool JobSpec.HardDelete`; `IReadOnlyList<string> JobSpec.HardDeleteArgs` (default empty); `internal static bool MainForm.UsesOtherConfig(IEnumerable<string> flags)`.

- [ ] **Step 1: Write the failing tests**
  - `SavedJob_KeepsHardDelete`: a settings JSON round trip keeps `true`; JSON without the field loads `false`.
  - `ScheduledSpec_CarriesHardDelete`: true for Copy, Sync, Move; false for Check, CryptCheck, Bisync.
  - `RunAsync_PassesHardDeleteArgsToTransfersOnly` (real rclone, temp folders): with `HardDeleteArgs = ["--no-such-flag"]`, Copy exits non-zero; Check and Bisync with `Resync = true, DryRun = true` exit 0.
  - `PreRunCheck_AddsTheFlag`: remote list has mega `r`; after `CheckRunRemotesAsync`, `run.Spec.HardDeleteArgs` equals `["--mega-hard-delete"]`.
  - `PreRunCheck_ReplacesStaleFlags`: spec already holds `--mega-hard-delete`, `r` is now dropbox; args are empty and exactly one warning contains `permanent delete not applied`.
  - `PreRunCheck_WithoutAList_AddsNothingAndWarns`: failing fake rclone plus `--password-command` in `ExtraArgs`; no refusal, args empty, one such warning. Same result for a spec whose `--config` names another file.
  - `PreRunCheck_LocalAndSftp_DoNotWarn`.
- [ ] **Step 2:** Run the filtered tests. Expected: FAIL (missing members).
- [ ] **Step 3:** Implement.
  - `RunAsync` adds `HardDeleteArgs` only in the plain transfer branch, before `ExtraArgs`, so a flag the user typed wins.
  - Add `private void ApplyHardDelete(JobRun run, IReadOnlyList<RcloneRemote> read)`: does nothing unless `Spec.HardDelete`; always overwrites `HardDeleteArgs`; warns once, naming the run and each `None` or `Unknown` side: `'<run>': permanent delete not applied to <sides>; files there are deleted the normal way.`
  - Call it on every path of `CheckRunRemotesAsync` that lets the run continue, with an empty list where nothing was read.
- [ ] **Step 4:** Run the whole suite. Expected: PASS.
- [ ] **Step 5:** Commit `feat: apply a job's permanent delete choice to its runs`.

### Task 3: Checkbox, explanation and confirmations

**Files:**
- Modify: `src/RcloneMount/UI/TransferDialog.cs`
- Test: `tests/RcloneMount.Tests/HardDeleteTests.cs`

**Interfaces:**
- Consumes: Tasks 1 and 2.
- Produces: fields `chkHardDelete`, `lblHardDelete`, and `private Func<string, DialogResult>? confirm` that tests set by reflection. Every Yes/No box in the dialog goes through it.

- [ ] **Step 1: Write the failing tests** (build dialogs like `SavedJobDialog` in `UiTextTests.cs`)
  - Box unticked on a new job; ticked when the saved job has it; enabled for mega.
  - Dropbox destination: disabled, unticked, note contains `has no permanent delete in rclone`. SFTP destination: disabled, note contains `already deletes permanently`. `--config other.conf` typed in Extra flags: disabled with a reason.
  - Move from mega to dropbox: enabled; the note says it applies to the source and names Dropbox.
  - Check, CryptCheck, Bisync: the spec and the saved job get `HardDelete == false`.
  - Real Start for Copy, Sync and Move: one confirmation containing `cannot be recovered`; answering No starts nothing. Dry-run Start asks nothing.
  - Save with a schedule and the box ticked asks the same; No saves nothing. Save without a schedule asks nothing.
  - Ticking or unticking makes a run of a saved job report job id `""`.
  - `RenameRemote` of the mega remote under a crypt remote keeps the box ticked after the next option change.
- [ ] **Step 2:** Run the filtered tests. Expected: FAIL.
- [ ] **Step 3:** Implement.
  - Place the box and its note under the dry-run and server-side boxes and move the controls below down.
  - Recompute when operation, either remote or Extra flags change. When no side is `Option`, untick and disable, and say why. Hide for Check, CryptCheck and Bisync.
  - Add the box to `InputSnapshot`. Set the note as the box's `AccessibleDescription`.
  - Start joins `Files deleted at <places> cannot be recovered.` to the Sync or Move warning, and asks it alone for Copy. Places are the `Option` and `AlreadyPermanent` sides.
  - `RenameRemote` also repoints wrapper settings in the dialog's list with `RcloneConfigService.RepointValue`.
- [ ] **Step 4:** Run the whole suite. Expected: PASS.
- [ ] **Step 5:** Commit `feat: offer permanent delete in the transfer window`.

### Task 4: Jobs list and documents

**Files:**
- Modify: `src/RcloneMount/UI/JobRow.cs`, `CHANGELOG.md`, `README.md` (transfer jobs section), `docs/MANUAL-CHECKS.md`, `docs/WORKLOG.md`, the spec's status line
- Test: `tests/RcloneMount.Tests/HardDeleteTests.cs`

**Interfaces:**
- Consumes: `TransferJob.HardDelete`, `HardDeletePolicy.Applies`.

- [ ] **Step 1:** Write `JobRow_SaysPermanentDelete`: a Sync job with the field shows `· permanent delete`; without it, or as Bisync, it does not.
- [ ] **Step 2:** Run it. Expected: FAIL.
- [ ] **Step 3:** Add the marker to the route line. Write the documents. The manual check: one real Sync on a MEGA or Drive test folder that deletes a file, then look in the service's bin; repeat unticked and see the file there.
- [ ] **Step 4:** Run `dotnet build --no-incremental --nologo -v q` (0 warnings) and `dotnet test --nologo -v q`. Expected: PASS.
- [ ] **Step 5:** Commit `feat: mark permanent-delete jobs in the list and document the option`.
