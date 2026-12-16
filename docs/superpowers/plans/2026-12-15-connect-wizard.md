# Connect Wizard Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** One guided window that takes a new user from "add a server" to a working drive or an uploading job, with the login tested and the upload previewed before anything changes.

**Architecture:** Pure logic first (key-file inspection, SFTP settings, wizard state, preview wording, create/rollback session) with xunit tests and no UI. Then one `ConnectWizardForm` that renders five steps over that logic. `MainForm.BtnAddRemote_Click` opens the wizard; the old provider picker + `EditRemoteForm` stays as "Use the full form". The wizard reuses `RemoteFolderDialog`, `RcloneConfigService.TestConnectionAsync`, `RcloneJobService.RunAsync` (dry run), `TransferDialog.RunWarning`, `JobQueueService.Enqueue`.

**Tech Stack:** C# / .NET 10 WinForms, xunit 2.9, rclone v1.76.1 (external process).

**Spec:** `docs/superpowers/specs/2026-12-15-connect-wizard-design.md`

## Global Constraints

- Messages for key files are copied verbatim from the spec table: "This is the public half. Pick the file without `.pub`." / "rclone cannot read PuTTY keys. In PuTTYgen use Conversions > Export OpenSSH key." / "This does not look like an SSH private key."
- Key files are judged by their first line, never by extension.
- New SFTP accounts always set `pin_host_key=true`.
- The login is tested (`TestConnectionAsync`) before Next works on step 2.
- Cancel leaves nothing half-made: an account the wizard created is deleted; one that already existed is never touched.
- Sync is never started without the delete count shown in step 5.
- UI follows the app: `DialogTheme.Apply(this)`, `GlyphButton` buttons, sentence-case text, no emoji.
- The worktree holds the user's uncommitted work in about 35 files (`git status`). Never `git add -A`, `git add .` or `git commit -a`. Stage and commit by explicit path (`git add -- <paths>` then `git commit -m "..." -- <paths>`). Never edit, format or revert a file this plan does not name. Baseline: 877 tests pass; they must still pass.
- Commit messages end with `Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>`.
- Run rclone only through the existing services. Never put a passphrase or password in the activity log or a message.

## Review Focus

1. A key file that is empty, binary, locked, or very large: `Unreadable`/`NotAKey`, no crash, only the first 16 KB is read.
2. Cancel while the login test or the preview is running: the run is cancelled, the account is rolled back once, no exception reaches the user.
3. Account name already used, differing only by case, or a single letter (Windows reads `q:` as a drive).
4. Keep-in-sync into the server's home folder (`""` or `"/"`): refused, because a sync there can delete a website.
5. Preview finds nothing to do, only deletes, or exactly one file: the button text is still correct ("Save job", "Delete 2 files", "Upload 1 file").

---

### Task 1: Key file inspector

**Files:**
- Create: `src/RcloneMount/Services/SshKeyInspector.cs`
- Test: `tests/RcloneMount.Tests/SshKeyInspectorTests.cs`

**Interfaces:**
- Produces:
  - `public enum SshKeyKind { Private, PublicKey, PuttyKey, NotAKey, Unreadable }`
  - `public sealed record SshKeyCheck(SshKeyKind Kind, bool Encrypted, string Message)`; `Message` is `""` for `Private`.
  - `public static SshKeyCheck SshKeyInspector.Inspect(string path)`
  - `public static string? SshKeyInspector.PublicKeyFor(string privateKeyPath)`

- [ ] **Step 1: Write failing tests** (temp files under `Path.GetTempPath()`, deleted in `finally`). Test names and assertions:
  - `Inspect_OpenSshUnencrypted_IsPrivateNotEncrypted`: body is base64 of `"openssh-key-v1\0"` + big-endian uint32 length + `"none"` + padding; `Kind == Private`, `Encrypted == false`.
  - `Inspect_OpenSshWithCipher_IsEncrypted`: same with cipher `"aes256-ctr"`; `Encrypted == true`.
  - `Inspect_LegacyPem_IsPrivate`: `-----BEGIN RSA PRIVATE KEY-----`; `Private`; with a `Proc-Type: 4,ENCRYPTED` line `Encrypted == true`.
  - `Inspect_Pkcs8_PlainAndEncrypted`: `BEGIN PRIVATE KEY` is not encrypted; `BEGIN ENCRYPTED PRIVATE KEY` is.
  - `Inspect_PublicKeyLine_ReturnsPublicHalfMessage` for `ssh-ed25519 AAAA me@pc`, `ssh-rsa ...`, `ecdsa-sha2-nistp256 ...`: `Kind == PublicKey`, `Message` equals the spec text.
  - `Inspect_PuttyFile_ReturnsConvertMessage`: first line `PuTTY-User-Key-File-3: ssh-ed25519`.
  - `Inspect_ByContentNotExtension`: a private key saved as `id.pub` is `Private`; a public line saved as `id` is `PublicKey`.
  - `Inspect_EmptyBinaryAndMissing`: empty file and random bytes are `NotAKey`; missing path and a directory are `Unreadable`.
  - `Inspect_SkipsBomAndBlankLeadingLines`.
  - `Inspect_ReadsOnlyFirst16KB`: a 50 MB sparse-ish file (write 1 MB of `'A'`) returns without reading it all (assert `NotAKey`, completes fast).
  - `PublicKeyFor_ReadsSiblingPubFile`: `id` + `id.pub` returns the first line of `id.pub` trimmed; no sibling and no `ssh-keygen` result returns `null`.

- [ ] **Step 2: Run to verify failure**
  Run: `dotnet test tests/RcloneMount.Tests --filter "FullyQualifiedName~SshKeyInspectorTests"`
  Expected: compile error, type not defined.

- [ ] **Step 3: Implement** the types above. Read at most 16 384 bytes with `FileStream`; catch `IOException`/`UnauthorizedAccessException` → `Unreadable`. Classify the first non-blank line after stripping a UTF-8 BOM. For `BEGIN OPENSSH PRIVATE KEY`, base64-decode the body, check the `openssh-key-v1\0` magic, read the length-prefixed cipher name; `Encrypted = cipher != "none"`. For PEM, `Encrypted` is true when a `Proc-Type:` line contains `ENCRYPTED` or the header is `BEGIN ENCRYPTED PRIVATE KEY`. `PublicKeyFor`: `<path>.pub` first, else run `ssh-keygen -y -f <path>` with a 5 s timeout and `-P ""`, `null` on any failure.

- [ ] **Step 4: Run to verify pass.** Same command; Expected: all pass.

- [ ] **Step 5: Commit** `git add src/RcloneMount/Services/SshKeyInspector.cs tests/RcloneMount.Tests/SshKeyInspectorTests.cs && git commit -m "feat: tell a private key from a public key or a PuTTY key by its first line"`

### Task 2: SFTP account settings and failure classes

**Files:**
- Create: `src/RcloneMount/Services/SftpAccount.cs`
- Test: `tests/RcloneMount.Tests/SftpAccountTests.cs`

**Interfaces:**
- Produces:
  - `public static Dictionary<string,string> SftpAccount.Values(string host, int port, string user, string? keyFile, string? keyPassphrase, string? password)` — keys `host`, `port`, `user`, `pin_host_key`=`"true"`; `key_file` and `key_file_pass` only when `keyFile` is non-empty (passphrase only when non-empty); `pass` only when `password` is non-empty and `keyFile` is empty.
  - `public enum SftpFailure { KeyRefused, Unreachable, HostKeyChanged, Other }`
  - `public static SftpFailure SftpAccount.Classify(string? error)`
  - `public static string? SftpAccount.EndpointError(string host, string portText)` — null when valid; messages "Enter the server's address." / "Port must be a number from 1 to 65535."

- [ ] **Step 1: Write failing tests:** `Values_WithKey_HasKeyFileAndPin` (exact dictionary), `Values_WithPassword_HasPassAndNoKey`, `Values_WithKeyAndPassword_IgnoresPassword`, `Values_PathWithSpacesAndUnicode_IsVerbatim` (`C:\Users\Zoë Ng\.ssh\id ed25519`), `Classify_*` theory: `"ssh: handshake failed: ssh: unable to authenticate, attempted methods [none publickey]"` → `KeyRefused`; `"dial tcp 1.2.3.4:22: i/o timeout"` and `"connection refused"` → `Unreachable`; `"knownhosts: key mismatch"` → `HostKeyChanged`; `"boom"`/`null` → `Other`; `EndpointError_*` for blank host, `"0"`, `"65536"`, `"abc"`, `"22"`.

- [ ] **Step 2: Run:** `dotnet test tests/RcloneMount.Tests --filter "FullyQualifiedName~SftpAccountTests"` — Expected: FAIL (not defined).

- [ ] **Step 3: Implement** the three members. `Classify` is case-insensitive substring matching.

- [ ] **Step 4: Run** — Expected: PASS.

- [ ] **Step 5: Commit** `git commit -m "feat: SFTP account settings that pin the host key, and a class for each way a login fails"` (add the two files first).

### Task 3: Wizard state and preview wording

**Files:**
- Create: `src/RcloneMount/UI/ConnectWizardState.cs`
- Test: `tests/RcloneMount.Tests/ConnectWizardStateTests.cs`

**Interfaces:**
- Consumes: `SshKeyInspector.Inspect`, `SftpAccount.EndpointError`, `RcloneRemote.DriveLetterError`.
- Produces:
  - `public enum WizardGoal { Drive, CopyOnce, KeepInSync }`
  - `public enum WizardStep { Kind, SignIn, Folder, Goal, Review }`
  - `public sealed class ConnectWizardState` with settable `string Account, Host, PortText = "22", User, KeyFile, Passphrase, Password, ServerFolder, LocalFolder, JobName`, `bool UseKey = true`, `bool LoginTested`, `WizardGoal? Goal`, `string DriveLetter`; and:
    - `string? NameError(IEnumerable<string> takenNames)` — empty; taken (ordinal-ignore-case); `RcloneRemote.DriveLetterError`; characters outside letters, digits, space, `_ - .`.
    - `string? FolderError` — non-null only when `Goal == KeepInSync` and `ServerFolder` is null/`""`/`"/"`: "Pick a folder on the server. Syncing into the home folder can delete other files there."
    - `bool CanLeave(WizardStep step, IEnumerable<string> takenNames)` — SignIn: valid name, valid endpoint, user set, (key: `Inspect` is `Private` and a passphrase is set when `Encrypted`; password: non-empty), and `LoginTested`. Folder: `ServerFolder != null`. Goal: `Goal != null`, `FolderError == null`, local folder exists for copy/sync, drive letter set for Drive. Kind, Review: true.
    - `void Invalidate()` — sets `LoginTested = false`; the form calls it when any sign-in field changes.
  - `public static class WizardPreview { public static string ButtonText(WizardGoal goal, int uploads, int deletes, string driveLetter); public static string? DeleteNotice(int deletes); }`

- [ ] **Step 1: Write failing tests:**
  - `ButtonText` theory: `(Drive,0,0,"X:")` → `"Connect drive X:"`; `(CopyOnce,0,0)` and `(KeepInSync,0,0)` → `"Save job"`; `(CopyOnce,7,0)` → `"Upload 7 files"`; `(CopyOnce,1,0)` → `"Upload 1 file"`; `(KeepInSync,7,2)` → `"Upload 7 files, delete 2"`; `(KeepInSync,0,2)` → `"Delete 2 files"`; `(KeepInSync,0,1)` → `"Delete 1 file"`.
  - `DeleteNotice(0)` is null; `DeleteNotice(2)` says "2 files on the server will be deleted".
  - `NameError`: `""`, `"q"`, `"Portal3"` when taken as `"portal3"`, `"a:b"`; `"portal3"` free → null.
  - `FolderError`: sync with `""` and `"/"` set; sync with `"/public_html/site"` null; copy with `""` null.
  - `CanLeave(SignIn)`: false until `LoginTested`; false with a `.pub` file; false with an encrypted key and empty passphrase; true with password and `LoginTested`; `Invalidate()` turns it false again.

- [ ] **Step 2: Run:** `dotnet test tests/RcloneMount.Tests --filter "FullyQualifiedName~ConnectWizardStateTests"` — Expected: FAIL.
- [ ] **Step 3: Implement** the state class and `WizardPreview` (plural rule: `1 file`, otherwise `N files`).
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "feat: wizard state, step rules and the wording of the final button"`

### Task 4: Create, test and roll back the account

**Files:**
- Create: `src/RcloneMount/Services/ConnectSession.cs`
- Test: `tests/RcloneMount.Tests/ConnectSessionTests.cs`

**Interfaces:**
- Produces:
  - `public interface IConnectBackend { Task CreateAsync(string name, string type, IReadOnlyDictionary<string,string> values); Task UpdateAsync(string name, IReadOnlyDictionary<string,string> values); Task DeleteAsync(string name); Task<RcloneConfigService.TestConnectionResult> TestAsync(string name, CancellationToken ct); }`
  - `public sealed class ConnectSession(IConnectBackend backend)` with `string? CreatedName { get; }`, `Task<RcloneConfigService.TestConnectionResult> SignInAsync(string name, string type, IReadOnlyDictionary<string,string> values, CancellationToken ct)`, `Task RollbackAsync()`, `void Keep()` (finish: forget the account so Rollback does nothing).

- [ ] **Step 1: Write failing tests** with a recording fake backend:
  - `FirstSignIn_CreatesThenTests`: calls `Create`, `Test` in that order; `CreatedName == name`.
  - `SecondSignInSameName_UpdatesNotCreates`.
  - `SecondSignInNewName_DeletesOldCreatesNew`.
  - `FailedTest_KeepsAccountForRetry_ButRollbackDeletesIt`.
  - `Rollback_DeletesOnlyWhatTheSessionCreated_AndOnlyOnce` (second call does nothing; `Keep()` then `Rollback()` deletes nothing).
  - `CancelDuringTest_ThrowsOperationCanceled_AndRollbackStillWorks`.
  - `RollbackWhenDeleteThrows_DoesNotThrow` (the failure is swallowed; the account name stays in `CreatedName` so the caller can tell the user).

- [ ] **Step 2: Run:** `dotnet test tests/RcloneMount.Tests --filter "FullyQualifiedName~ConnectSessionTests"` — Expected: FAIL.
- [ ] **Step 3: Implement** `ConnectSession`; add `internal sealed class RcloneConnectBackend : IConnectBackend` in the same file, wrapping `RcloneConfigService` (`CreateRemoteAsync(..., obscurePasswords: true)`, `UpdateRemoteAsync(..., true)`, `DeleteRemoteAsync`, `TestConnectionAsync(name, TimeSpan.FromSeconds(30), ct)`).
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "feat: create the account while the wizard tests it, and take it back on cancel"`

### Task 5: Wizard window, steps 1 and 2

**Files:**
- Create: `src/RcloneMount/UI/ConnectWizardForm.cs`
- Test: `tests/RcloneMount.Tests/ConnectWizardFormTests.cs` (`[Collection(nameof(SharedStatics))]`, use `Sta(() => ...)` and the reflection helpers from `DialogPolishTests`)

**Interfaces:**
- Consumes: `ConnectWizardState`, `ConnectSession`, `SftpAccount`, `SshKeyInspector`.
- Produces:
  - `public enum WizardOutcome { Cancelled, UseFullForm, UseOtherProvider, Finished }`
  - `public sealed class ConnectWizardForm : Form` with ctor `ConnectWizardForm(IConnectBackend backend, IEnumerable<string> takenNames, Func<string, string, CancellationToken, Task<IReadOnlyList<string>>> listFolders, Func<JobSpec, CancellationToken, Task<RunActivity>> preview, IEnumerable<string> freeDriveLetters)`, `WizardOutcome Outcome`, `ConnectWizardState State`, `string? CreatedAccount`.
  - Private fields tests reach by name: `btnNext`, `btnBack`, `lblKeyMessage`, `txtHost`, `txtPort`, `txtUser`, `txtKeyFile`, `txtPassphrase`, `txtPassword`, `rdoKey`, `rdoPassword`, `btnTest`, `lblResult`, `txtPublicKey`, `btnCopyKey`.

- [ ] **Step 1: Write failing tests:**
  - `Opens_OnKindStep_WithNextEnabled_AndBackDisabled`.
  - `ChoosingCloud_ClosesWithUseOtherProvider`; `UseTheFullForm_ClosesWithUseFullForm`; `FTP_ShowsTheSftpFirstNote_AndCanStillContinue`.
  - `SignIn_NextStaysOffUntilLoginTested` (fake backend returns success): fill fields → `Next` disabled; click Test → enabled; edit the host → disabled again.
  - `PickingAPubFile_ShowsThePublicHalfMessage_AndKeepsNextOff`; same for a PuTTY file (Message verbatim) and for an encrypted key (passphrase box becomes visible).
  - `KeyRefused_ShowsPublicKeyWithCopy`: fake `TestAsync` returns an error `"ssh: unable to authenticate"`; with a sibling `.pub`, `txtPublicKey.Text` equals its first line and `btnCopyKey` is visible; with none, the message says where to add the key without a box.
  - `Unreachable_SaysTheServerCannotBeReached`.
  - `PasswordBoxes_AreMasked` (`UseSystemPasswordChar` on `txtPassphrase`, `txtPassword`).
  - `Cancel_RollsBackTheCreatedAccount` (fake records `Delete`), and `Esc` behaves the same.
  - `Dialog_FitsAt150PercentScale_NothingOverlaps` using the pattern in `SchedulePickerTests`.

- [ ] **Step 2: Run:** `dotnet test tests/RcloneMount.Tests --filter "FullyQualifiedName~ConnectWizardFormTests"` — Expected: FAIL (type not defined).
- [ ] **Step 3: Implement** the form shell (header with "Step N of 5", content panel, Back / Next / Cancel, "Use the full form" link) and steps Kind and SignIn. Key Browse opens `OpenFileDialog` at `%USERPROFILE%\.ssh` (`CheckFileExists`, all files); on selection and on text change run `SshKeyInspector.Inspect` and show its `Message` in `lblKeyMessage`. Test button calls `ConnectSession.SignInAsync` with `SftpAccount.Values`; success sets `State.LoginTested` and shows "Connected in N ms"; failure shows `SftpAccount.Classify` text plus, for `KeyRefused`, the public key box. Every sign-in field change calls `State.Invalidate()`. Cancel/Close calls `RollbackAsync` and awaits it before closing (cancelling any running test first).
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "feat: connect wizard window with the kind and sign-in steps"`

### Task 6: Wizard steps 3 to 5

**Files:**
- Modify: `src/RcloneMount/UI/ConnectWizardForm.cs`
- Test: `tests/RcloneMount.Tests/ConnectWizardFormTests.cs`

**Interfaces:**
- Consumes: `RemoteFolderDialog(string remoteName, string startPath, Func<string,CancellationToken,Task<IReadOnlyList<string>>> list)` and its `SelectedPath`; `TransferDialog.RunWarning(op, resync, source, dest)`; `JobSpec`.
- Produces on `ConnectWizardForm`: `JobSpec? ResultJob` (null for Drive; `DryRun = false`), `TransferJob? ResultSavedJob`, `Mount? ResultMount`.

- [ ] **Step 1: Write failing tests** (fake `listFolders` and `preview`):
  - `FolderStep_NextStaysOffUntilAFolderIsPicked`; the folder box shows the picked path.
  - `GoalStep_DriveNeedsALetter_CopyAndSyncNeedAnExistingLocalFolder`.
  - `GoalStep_KeepInSync_WithServerHomeFolder_ShowsFolderError_AndNextOff`.
  - `Review_Copy_RunsPreviewAndNamesTheButton`: preview returns `PlannedTotal 7, PlannedDeletes 0` → `btnNext.Text == "Upload 7 files"`; sync with 2 deletes → `"Upload 5 files, delete 2"` and the red notice is visible.
  - `Review_NothingToDo_SaysSaveJob`.
  - `Review_PreviewFails_ShowsTheError_AndOffersNoFinish`.
  - `Review_Drive_FinishSetsResultMountWithRemotePathAndLetter`.
  - `Finish_SetsOutcomeFinished_AndKeepsTheAccount` (fake backend: no `Delete`).
  - `BackAfterReview_CancelsPendingPreview`.
  - `ResultJob_UsesLocalSourceAndServerDestination_NotDryRun` (`Operation` `Copy` / `Sync`, `SourceRemote == ""`, `DestRemote == account`).

- [ ] **Step 2: Run:** `dotnet test tests/RcloneMount.Tests --filter "FullyQualifiedName~ConnectWizardFormTests"` — Expected: new tests FAIL.
- [ ] **Step 3: Implement** the three steps. Folder: a read-only box + Browse button that opens `RemoteFolderDialog` with `startPath = ""`. Goal: three radio buttons with one-sentence explanations; Drive shows a drive-letter drop-down (`freeDriveLetters`); Copy/Sync show a local-folder box + Browse (`FolderBrowserDialog`). Review: on entry build the dry-run `JobSpec` (`DryRun = true`), call `preview` under a `CancellationTokenSource`, then set the button with `WizardPreview.ButtonText(goal, PlannedTotal - PlannedDeletes, PlannedDeletes, letter)`; show `WizardPreview.DeleteNotice` in red; job name box prefilled `"Upload to <account>"`. Drive review shows a text summary only. Upload only; downloading to the PC is not in the wizard.
- [ ] **Step 4: Run** — Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "feat: connect wizard folder, goal and review steps"`

### Task 7: Open the wizard from Add account

**Files:**
- Modify: `src/RcloneMount/MainForm.RemoteOps.cs` (`BtnAddRemote_Click`, line ~308)
- Test: `tests/RcloneMount.Tests/ConnectWizardIntegrationTests.cs` (new; `AccountsPageTests.cs` holds uncommitted user work, leave it alone)

**Interfaces:**
- Consumes: everything from Tasks 1–6; `MainForm.CreateRemoteAsync`, `RefreshRemotesAsync`, `UpsertJob(TransferJob)`, `mounts`, `SaveSettingsAsync`, `jobQueue.Enqueue(JobSpec, string displayName, string jobId)`, `RunOAuthAsync`.

- [ ] **Step 1: Write failing tests:** `AddAccount_OpensTheWizard` (a seam `Func<ConnectWizardForm, DialogResult>? showWizard` set by tests, like `confirmJobDelete`); `FullFormOutcome_OpensTheProviderPickerFlow`; `UseOtherProvider_PicksProvider_CreatesAccount_ThenContinuesAtTheFolderStep`; `Finished_Copy_SavesAJobAndQueuesItNow` (jobs list gains one job with `DryRun == false`; `jobQueue` has one run); `Finished_Drive_AddsAMountAndSavesSettings`; `Cancelled_ChangesNoJobsMountsOrAccounts`; `RcloneMissing_StillShowsLocateMessage`.
- [ ] **Step 2: Run:** `dotnet test tests/RcloneMount.Tests --filter "FullyQualifiedName~AccountsPageTests"` — Expected: new tests FAIL.
- [ ] **Step 3: Implement.** Move the current body of `BtnAddRemote_Click` (provider picker, `EditRemoteForm`, create, OAuth) unchanged into `private async Task AddAccountWithFullFormAsync()`. `BtnAddRemote_Click` keeps the `configService is null` check, then builds `ConnectWizardForm` (`RcloneConnectBackend` over `configService`; `listFolders` = `configService.ListFoldersAsync(name, path, Array.Empty<string>(), ct, remotes.Select(r => r.Type))`; `preview` = `jobService.RunAsync(spec, progress, ct, "", activity)` returning the `RunActivity`; free letters: read the rule in `AddMountForm.AvailableDriveLetters` and mirror it in a small private helper in `MainForm.RemoteOps.cs`; do not edit `AddMountForm.cs`, it holds uncommitted user work), shows it, and on the outcome: `UseFullForm` → `AddAccountWithFullFormAsync()`; `UseOtherProvider` → provider picker + editor + create + OAuth as before, then re-open the wizard starting at the Folder step for that account; `Finished` → `RefreshRemotesAsync()`, then add the mount (`mounts.Add`, `SaveSettingsAsync`) or `UpsertJob` + `jobQueue.Enqueue`. After every outcome call `RefreshRemotesAsync()`.
- [ ] **Step 4: Run** the filter, then the whole suite: `dotnet test tests/RcloneMount.Tests` — Expected: all pass (822 before this work plus the new ones).
- [ ] **Step 5: Commit** `git commit -m "feat: Add account opens the connect wizard; the old form stays as Use the full form"`

### Task 8: Docs, graph and a real run

**Files:**
- Modify: `CHANGELOG.md` (under `## [Unreleased]`), `docs/MANUAL-CHECKS.md` (new section 14, "Connect wizard")

- [ ] **Step 1:** Add the CHANGELOG entry (one bullet: the wizard, key-file messages, host key remembered, preview before sync). Add MANUAL-CHECKS section 14 with checks: key refused shows the public key and Copy; `.pub` and `.ppk` messages; password login; encrypted key asks for a passphrase; Cancel after a successful test removes the account from the Accounts page; sync into the home folder is refused; sync preview shows deletes in red; first connect pins the key and a second connect to the same account works (finds where `pin_host_key` stores it: `rclone config dump`, note the field in the check); drive finish mounts the letter.
- [ ] **Step 2:** Run `graphify update .` from the worktree.
- [ ] **Step 3:** Build and run the real app: `dotnet build -c Release`, start the exe, open Add account, walk the five steps against a real server with a key, and against a wrong key. Record what happened in the final report; anything not run is listed as not verified.
- [ ] **Step 4:** Full suite `dotnet test` — Expected: all pass.
- [ ] **Step 5: Commit only** `docs/MANUAL-CHECKS.md`: `git add -- docs/MANUAL-CHECKS.md && git commit -m "docs: connect wizard manual checks" -- docs/MANUAL-CHECKS.md`. `CHANGELOG.md` already holds the user's uncommitted entries: edit it but leave it uncommitted. Do not commit `graphify-out`.

---

## Left out on purpose

- Downloading from a server to the PC (the wizard uploads only).
- First-run auto-popup: the empty Drives page already calls Add account, which now opens the wizard.
- A browse button for server folders in the existing job window (problem 4 in the spec is solved only inside the wizard).
- Reconnecting a job after its account is recreated (problem 6 in the spec).
- Which rclone release first has `pin_host_key`: checked on v1.76.1 only.
