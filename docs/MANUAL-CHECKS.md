# RcloneMount 1.1 manual checks

Purpose: things the 273 automated tests cannot prove. Run them on your own PC with real drives before release. Steps come from the agent reports (later fix rounds win) and CHANGELOG.md.
Record: write pass / fail / note on each "Result" line. Mark a failed check with the build version. Checks marked WARNING can shut the PC down or touch real data: read the line first.
Not done yet: nobody has launched the app for any check below. UI items are unverified.

**Open question that decides the shutdown design:** after "Shut down anyway", does Windows send WM_ENDSESSION to RcloneMount?
How to tell: run S7 (window hidden, idle, drive mounted). In that case the app does nothing at the shutdown query and unmounts only in its WM_ENDSESSION handler. After the restart, a clean unmount in the activity log means yes. No unmount lines means no (rclone was only killed by the job object). S5 cannot decide it, because the hold step already saves totals.
UNCLEAR: the reports do not name the exact log line. First do a normal tray Exit with a drive mounted and note what the activity log says; compare.

**Setup A (used by many checks).** Use a test remote that is safe to write to. Edit its mount: VFS cache mode `writes` or `full`, Extra flags `--vfs-write-back 60s`. Mount it. Copy a file onto the drive. Within about 2 s the row shows "1 upload pending" (amber). It disappears about 60 s later.

---
## 1. Shutdown and exit
WARNING (S4 to S9): these can shut down or sign out the PC. Save all work. Use a test remote and a harmless job (copy a large local folder to a temp folder).

**S1. Keep-awake while a job runs.** Proves the PC will not idle-sleep during a job.
Steps: start a long copy job. In an elevated prompt run `powercfg /requests`. Repeat with the window hidden in the tray. After the job ends wait 2 s and run it again.
Expected: SYSTEM section lists `[PROCESS] ...\RcloneMount.exe` during the job, in both window states; not listed after.
Result: ____

**S2. Keep-awake while uploads are pending.** Steps: Setup A, then `powercfg /requests` while the row shows "1 upload pending".
Expected: RcloneMount listed; gone about 2 s after the label clears.
Result: ____

**S3. Exit while busy releases the block.** Steps: exit the app while a job runs (the uploads prompt may appear; use Exit anyway if so), then `powercfg /requests`.
Expected: RcloneMount no longer listed.
Result: ____

**S4. Shutdown held, window open.** WARNING: real shutdown attempt.
Steps: start a job, keep the main window open, Start > Shut down. On the Windows screen click Cancel.
Expected: Windows lists RcloneMount with "A transfer job is running." App and job keep running. Activity log has "Windows shutdown held: ...".
Result: ____

**S5. "Shut down anyway", window open.** WARNING: the PC really shuts down.
Steps: repeat S4 but choose "Shut down anyway". After the reboot open `%AppData%\RcloneMount\transfer-totals.json`, then start the app.
Expected: `LastUpdatedUtc` is at about the shutdown time and the totals are not reset to 0. The job resume prompt appears. Drives were unmounted (best effort).
Result: ____

**S6. Hidden in the tray, busy.** WARNING: the PC really shuts down.
Steps: run a job, hide the window to the tray, choose Start > Shut down. Note whether Windows lists RcloneMount.
Expected: RcloneMount does NOT hold the shutdown (old best-effort path). Keep-awake still worked beforehand (S1 hidden).
Result: ____

**S7. Hidden, idle, drive mounted: real shutdown.** WARNING: the PC really shuts down. This answers the open question above.
Steps: mount a drive, no job, no uploads, hide the window. Shut down. After the restart read the activity log or rclone mount log, and check `transfer-totals.json`.
Expected: a clean unmount is logged; lifetime totals are intact (not reset to 0).
Result: ____ (WM_ENDSESSION received: yes / no)

**S8. Hidden, shutdown cancelled.** WARNING: starts a shutdown, then you cancel it.
Steps: mount a drive and hide the app to the tray. Open Notepad, type text, do not save. Start > Shut down. When Windows lists Notepad as blocking, click Cancel.
Expected: tray icon still there, drive still mounted, window opens from the tray, tray Exit still works.
Result: ____

**S9. Idle sign-out does not block.** WARNING: signs you out. Steps: no job, no pending uploads, window open, sign out or shut down.
Expected: RcloneMount does not block (old behaviour).
Result: ____

---
## 2. Uploads guard
WARNING: these touch real mounts and settings. Use Setup A with a test remote. In U3 and U5 click Cancel every time. Only suspend the rclone.exe that this one mount started (U4).

**U1. Row label.** Steps: Setup A. Then mount a second drive with cache mode `off` and copy a file.
Expected: label shows and clears as in Setup A; the `off` mount never shows it and nothing prompts.
Result: ____

**U2. Exit prompt.** Steps: with the label showing, tray > Exit. Click Cancel. Exit again, click Wait. Exit again, click "Exit anyway".
Expected: "Uploads still pending" dialog each time. Cancel: app and drive stay. Wait: text "Waiting for 1 upload to finish...", app exits by itself after the upload, file is on the remote. Exit anyway: app exits; next start the activity log shows "Exit went ahead with 1 mount upload(s) pending...".
Result: ____

**U3. Every unmount path shows the guard.** Steps: with the label showing, try each and click Cancel: row Unmount; tray Unmount; ACTIVE-row unmount; Settings > Restore (both entry points); Install rclone update; Locate rclone; Install RcloneMount update (only after the download; needs a newer release, otherwise skip).
Expected: the dialog appears each time, its destructive button reads "<Action> anyway", Cancel keeps the mount.
Result: ____

**U4. Rclone not answering is never "done".**
Steps: label showing. Suspend that mount's rclone.exe in Resource Monitor. Click row Unmount, then Wait. Resume the process.
Expected: dialog says "can't reach rclone" and Wait shows "Can't reach rclone right now. Still waiting..." and does not close. After resume it closes only once the upload finishes.
Result: ____

**U5. Remove mount, rename remote, delete remote.** Steps: label showing. Try each, then Cancel.
Expected: the dialog says "Going ahead now stops them. These files will NOT be uploaded; they stay only in rclone's local cache." Text fits (2 lines).
Result: ____

**U6. CLI refuses.** Steps: label showing. In a terminal: `RcloneMount.exe --unmount <name>` then `echo %ERRORLEVEL%`.
Expected: message "'X' at Y: still has uploads pending. Try again when they finish, or unmount it in the app."; exit code 6 (not 5); drive stays mounted.
Result: ____

**U7. Scheduler paused while the Exit prompt is open.** Steps: label showing, a scheduled job due within a minute. Open the Exit prompt and wait past the due time. Then click Cancel.
Expected: the job does not start while the prompt is open; after Cancel it starts on the next 30 s tick.
Result: ____

**U8. Prompt is visible.** Steps: (a) while the Exit prompt is open click tray > Exit again. (b) Hide the window to the tray, tray > Exit. (c) Minimise the window, copy a large file to the drive, tray > Exit.
Expected: (a) the same prompt comes to the front, no second prompt. (b) and (c) prompt appears on top, centred, visible.
Result: ____

---
## 3. Encrypted rclone.conf
WARNING: back up `%AppData%\rclone\rclone.conf` first (or use a test Windows account). This encrypts your config.

**E1. Unlock dialog.** Steps: back up the file. In a terminal run `rclone config encryption set`. Quit and start RcloneMount. In the "Unlock rclone.conf" dialog check Tab order, Alt+P, Esc. After Esc check Settings. Restart, then enter the right password with Enter.
Expected: Esc gives status "rclone.conf is encrypted and still locked. Click Refresh to enter its password." and all mounts are still listed in Settings (none deleted). Right password: remotes load, auto-mounts start.
Result: ____

**E2. No prompt next time; jobs run unattended.** Steps: restart the app. Run a scheduled or queued job.
Expected: no prompt (password stored); job succeeds.
Result: ____

**E3. Password changed while running.** Steps: in the rclone terminal change the password (`rclone config`, `s`, `a`). Click Refresh. Enter a wrong password. Click Refresh again and enter the right one. Optionally run a job before Refresh.
Expected: dialog appears once; a wrong entry gives the "still locked" status with no second dialog. Right password works. A job run before Refresh fails with rclone's decrypt error ending "Open RcloneMount and click Refresh to enter the config password again."
Result: ____

**E4. Rename locked, prune stays encrypted.** Steps: Edit a remote. Then switch an S3 remote's provider, save, run `rclone config show <name>`.
Expected: the name field is read-only with "rclone.conf is encrypted, so the name can't be changed here. Rename with 'rclone config' in the rclone terminal."; other edits are kept and nothing is unmounted. Old keys are gone and the file is still encrypted (needs rclone 1.75+; older rclone leaves them and the activity log warns "Old options were left in place").
Result: ____

**E5. Hidden start.** Steps: start with the window hidden (autostart or `--minimized`) with an encrypted config and no stored password.
Expected: the dialog shows in the taskbar and on top.
Cleanup: `rclone config encryption remove`, or restore your backup.
Result: ____

---
## 4. Schedules and failed-job balloon
WARNING: use a test profile or harmless jobs. Jobs really run when due.

**C1. Bad schedule in the job dialog.** Steps: new job, type `daily 25:00`, then `nonsense`, then clear the box. Check in light and dark themes.
Expected: red message under the box; Save shows a warning and does not save. `nonsense` message lists the formats. Cleared: error gone, Save works. The message is one full line, not cut off (it is 13 px high) and clear of the Extra flags box. Narrator announces the error on the Schedule box.
Result: ____

**C2. `every 1h` does not run at once.** Steps: fresh profile, save a job with `every 1h`.
Expected: no run starts; row shows `next run <weekday> HH:MM` about 1 h ahead (no "today"/"tomorrow").
Result: ____

**C3. Daily job fires once.** Steps: save `daily HH:MM` 2 minutes ahead. Wait. After it finishes edit the job and press Update.
Expected: enqueued once within about 30 s of that time; row then shows `next run <weekday> HH:MM`; Update does not fire it again.
Result: ____

**C4. Edit during a run.** Steps: during a scheduled run edit the job and press Update. Let the run finish. Restart the app.
Expected: row shows the result; restart does not offer to resume it.
Result: ____

**C5. Jobs row layout (eyeball).** Steps: Jobs tab, job with a last run and a schedule. Resize the window narrower and wider.
Expected: the last-run / next-run text does not run under the action buttons. UNCLEAR: reports give no width at which it overlaps.
Result: ____

**C6. Failed job balloon.** Steps: Notifications on. Run a job that fails (copy from a local folder that does not exist). Then give it `daily HH:MM` 2 minutes ahead and let it fail.
Expected: balloon "Transfer job failed" with the job name and rclone's last error line (at most 150 characters). Scheduled failure: exactly one balloon, not repeated on later queue updates.
Result: ____

**C7. No balloon cases.** Steps: (a) Notifications off (Settings or tray silence), fail the job. (b) Notifications on, cancel a long running job from its row.
Expected: (a) no balloon; activity log shows `Scheduled job '...' failed`. (b) row says Cancelled and no balloon.
Result: ____

**C8. Remote removed outside the app.** Steps: Notifications on. Save two jobs on a test remote, one with `daily HH:MM` 2 minutes ahead. Do not click Refresh. In the rclone terminal run `rclone config delete <name>` and wait for the scheduled time. Click Refresh twice. Create the remote again and press Run on a job.
Expected: at the scheduled time nothing is transferred; one "Saved jobs stopped" balloon and one activity log line name both jobs; both rows say the remote is no longer in the rclone configuration; no new notice on Refresh; Run still asks you to pick a remote.
Result: ____

**C9. Mount whose remote is missing.** WARNING: uses `rclone config delete`; use a test remote only. Steps: Notifications on. Add two mounts on the test remote, one with Auto-mount. Exit. Delete the remote in a terminal (`rclone config delete <name>`), keeping at least one other remote. Start the app. Click Refresh twice. Select the remote's entry in the services list. Click Mount, use the tray entry's Mount, and run `RcloneMount.exe --mount <name>`. Click Edit and press OK without choosing a remote. Create the remote again, click Refresh, then Mount. Repeat once with `RCLONE_CONFIG` pointing at an empty file before starting.
Expected: both mounts are kept with the same remote name; one "Mounts blocked" balloon and one activity log line name both drive letters; no new notice on Refresh; no rclone.exe starts; the row shows "Blocked" and its full text is readable; the button, tray and CLI give the same reason; Edit shows no preselected remote and refuses OK; after the remote is back the row is normal and mounts. With the empty config the rows are still listed, without the blocked text and without a balloon.
Mixed case: also give the test remote a saved job, and keep one other mount on a present remote with Auto-mount on, so that "Mounts blocked", "Saved jobs stopped" and the auto-mount balloon all happen at one start. Windows may replace one balloon with another; check which are seen, and that the activity log has both notices.
Result: ____

**C10. Mount of an environment remote.** Steps: set `RCLONE_CONFIG_ENVTEST_TYPE=local`, add a mount in `settings.json` with remote name `envtest` while the app is closed, start the app. Mount it, unmount it, and open Edit.
Expected: the mount is listed under `envtest`, is not marked blocked, mounts, and Edit keeps `envtest` selected.
Result: ____

---
## 5. Mount editor and cache
WARNING (M4): copies over 1 GB through a real drive. Use a test remote and check free disk space.

**M1. Editor layout.** Steps: Edit Mount in light and dark themes. Click Browse.
Expected: new rows (Cache folder, Max cache size, Keep disk free) fit; hints "e.g. 10G, 500M, off. A bare number is KiB." and "e.g. 20G. A bare number is KiB." are readable and not cut off; Browse picks a folder.
Result: ____

**M2. Validation.** Steps: Max cache size `10GB`, OK. Then `10GIB`, OK. Then `10G`, OK; reopen.
Expected: `10GB` and `10GIB` show a red message, the dialog stays, focus moves to the invalid box. `10G` saves and is kept on reopen (`10GiB`, `10gib`, `off` also accepted).
Result: ____

**M3. 125% scale (eyeball).** Steps: Windows display scale 125%, open Edit Mount (the form is 540 px tall).
Expected: nothing clipped, OK/Cancel reachable. UNCLEAR: reports do not say what a failure looks like beyond clipping, or what screen height is needed.
Result: ____

**M4. Cache cap.** Steps: Max cache size `1G`, mount, copy more than 1 GB through the drive.
Expected: cache folder stays near 1 GB (rclone says the cap is not a hard limit).
Result: ____

---
## 6. Drive banner (Task 18)
WARNING (D5): Reconnect re-authorises a real Google account. Use a test remote.

**D1. Banner shows only when it should.** Steps: select Drive and Google Photos remotes with no client_id; then a Drive remote with its own client_id, a service-account Drive, and a non-Google remote.
Expected: amber banner under the header only on the first two kinds. No banner on the others.
Result: ____

**D2. Link target.** Steps: click "Making your own client_id" on a Drive remote, then on a Photos remote.
Expected: browser opens the rclone Drive section, then the Photos section.
Result: ____

**D3. Text fits.** Steps: look at the banner at default width, then narrow the window and raise the Windows text scale, in light and dark themes.
Expected: 3 to 4 lines at default width; banner grows with the wrapped text and the last line is never clipped.
Result: ____

**D4. Live theme switch.** Steps: with the banner showing, switch theme (Settings or Windows dark/light). Look at the banner link and the About tab links.
Expected: link is readable in dark mode and both follow the new theme's colours at once.
Result: ____

**D5. Fix flow.** WARNING: see above. Steps: Edit the remote, paste client_id and secret, save, Reconnect.
Expected: banner disappears after refresh. UNCLEAR: reports did not check in a running UI that the editor shows client_id/client_secret fields for Drive/Photos.
Result: ____

---
## 7. Dir cache and vfs/refresh
**R1. Per-backend cache flags.** Steps: mount a Google Drive or OneDrive remote and an S3 or WebDAV remote. In Task Manager Details (add Command line column) read each rclone.exe command line.
Expected: Drive/OneDrive: `--dir-cache-time 1000h --poll-interval 15s`. S3/WebDAV: `--dir-cache-time 15s`.
Result: ____

**R2. New folder shows after a job.** Steps: mount a remote. Run a Copy job into a folder that does not exist yet on it. Watch Explorer without pressing F5. Then read the activity log.
Expected: the folder chain down to the job's target appears when the job ends. Deeper folders update at the next change check or 15 s. No "Could not refresh mount" line.
Result: ____

---
## 8. UI fixes: keyboard, Narrator, scaling, themes
Old layout: U1 to U3 and U7 describe the top tabs and the services list. Sections 9 to 13 replace them. In older sections read "mount" as "drive", Mount / Unmount as Connect / Disconnect, and "remote" or "service" as "account".
**U1. Keyboard only.** Steps: start the app, do not touch the mouse. Press Tab repeatedly, then Shift+Tab. On a top tab press Space, then Enter. In the services list press Down, Up, Home, End, Enter. Type in "Search services" so the selected service is hidden, then Tab.
Expected: order is top tabs, search box, services list (one stop), the five buttons under it, then the right pane. A visible blue ring marks the focused tab, list button or service. Space and Enter open the tab and focus stays on it. Arrows change the selected service and the right pane. After the search, Tab lands on the first service shown. A mouse click on a tab leaves no ring.
Result: ____

**U2. Focus after a refresh.** Steps: focus the "Refresh service list" button, press Enter; then focus a service and wait for a mount state change (mount from the tray).
Expected: focus does not jump to another control or window.
Result: ____

**U3. Narrator.** Steps: turn Narrator on (Ctrl+Win+Enter). Tab through the tabs, the services list and its buttons.
Expected: tabs say their name, and the open one says "Current tab"; the list is announced as "Services"; each service says name, type, mount count, running count and whether it is selected; the buttons say "Add service", "Remove selected service", "Refresh service list", "Open rclone config (CLI)", "rclone terminal".
Result: ____

**U4. Busy drive row.** Steps: set Windows scaling to 100%, 150% and 200% (sign out and in each time). Shrink the window to its smallest. Copy several large files to a mounted drive.
Expected: "n uploads pending", the speed, the drive path, "VFS ..." and the free space with its bar never draw over each other. The speed may disappear first, and at 200% the free space, when the row is too narrow.
Result: ____

**U5. Failed auto-mount.** Steps: set a mount to auto-mount with an invalid extra flag (for example `--no-such-flag`), restart the app.
Expected: the row shows a red "Failed" label, also while it retries. Click Unmount from the tray or edit the mount: the label returns to "Auto". After a successful mount it shows "Auto-mounted".
Result: ____

**U6. Both themes.** Steps: in Settings switch Light and Dark while the window is open; open Remove on a mount.
Expected: all text readable; no control keeps the other theme's colours; the amber Remove button has white text in light and dark text in dark.
Result: ____

**U7. First start.** Steps: use an empty rclone config and no mounts.
Expected: the right pane says "No services yet. Click + (Add service) at the bottom left to add one."
Result: ____

---
## 9. Drives page and side bar
Run these on the trial build with the real settings. WARNING: auto-mount drives connect when the app starts, so exit any installed RcloneMount first (a second copy only brings the first to the front). Reference images from made-up data are in `docs/design/redesign/trial/`.

**V1. Every row state.** Steps: bring drives into each state in turn: connected; connected with "starts with Windows"; off; auto-mount that failed (bad extra flag such as `--no-such-flag`); account removed from rclone.conf (rename the remote outside the app, press Try again on the Drives page or refresh); drive letter already used by another rclone; rclone running but the letter not answering (end the Explorer view of it or pause rclone); with pending uploads (Setup A).
Expected: grouped Needs attention, Connected, Not connected, in that order, with the count after each heading. Each row shows its letter tile, "account / path", the status word in its colour, a plain reason, and the one button that fixes it (Open, Connect, Try again, Reconnect now, Edit drive…). Free space and its bar show only for a connected drive, and not when the window is narrow. Nothing draws over anything else; a long title ends in "…". The summary line under "Drives" and the count on the Drives side-bar item ("Drives · 2") match the rows.
Result: ____

**V2. Every key.** Steps: Tab into the list (one stop), then press Down, Up, Home, End, Enter, Space, Delete, Menu key (and Shift+F10) on rows in different states. Then Ctrl+1 to Ctrl+6, Ctrl+N, Ctrl+F from the list and from a side-bar item. Cancel every confirmation.
Expected: arrows, Home and End move between rows and skip the group headings; focus ring is visible. Enter does the row's button (opens a connected drive, connects an off one). Space connects or disconnects. Delete asks before removing. Menu key and Shift+F10 open the ⋯ menu. Ctrl+1 to Ctrl+6 open Drives, Transfers, Jobs, Accounts, Log, Settings and put focus on that side-bar item. Ctrl+N opens Add drive (only when it is enabled, and only on the Drives page). Ctrl+F focuses and selects the filter box. Typing in the filter hides rows that do not match and says "No drives match" when none do.
Result: ____

**V3. The ⋯ menu.** Steps: open it from the button, by right-click on a row and by the Menu key, on a connected drive, an off drive and a drive whose account is missing.
Expected: Disconnect or Connect (with "Space"), Edit drive…, the copy/sync/move/check/bisync items, Show account, Show log, Remove drive… (with "Del"). The transfer items are left out for a missing account. Each item does what it says; the menu closes on Esc and focus returns to the row. The menu is dark in dark mode.
Result: ____

**V4. Narrator on one row.** Steps: Narrator on (Ctrl+Win+Enter). Move onto one row with the arrow keys. The row's two buttons are not Tab stops (the row's keys cover them), so use Enter and the Menu key.
Expected: Narrator reads the drive letter, "account / path", the status word and the reason, for example "G: gdrive / whole drive, Connected, starts with Windows". The list is called "Drives". Enter's action is named ("Open"). A status change while the row has focus may not be announced (known).
Result: ____

**V5. Theme switch while open.** Steps: with the Drives page showing several rows and one focused, switch Light and Dark in Settings, then change the Windows theme.
Expected: side bar, rows, tiles, status colours, the filter box, the notice and the status strip all follow at once; no control keeps the other theme's colours; the focus ring stays.
Result: ____

**V6. 150% scaling.** Steps: set Windows scaling to 150%, sign out and in, start the app, open the Drives page, then the other pages. Repeat at 125% and 200%.
Expected: letters, titles and buttons are not cut off, rows grow with the text, the ⋯ and primary buttons do not overlap the text. UNCLEAR: the other pages use fixed pixel sizes and may still clip (known); report which page and where. Press 100% layout against `docs/design/redesign/trial/`.
Result: ____

**V7. Reconnect with pending uploads.** Steps: Setup A, then make the drive "Not responding" (so Reconnect now shows), or use ⋯, Disconnect while "1 upload waiting" shows. Press Reconnect now.
Expected: the pending-uploads prompt appears before anything is stopped. Cancel keeps the drive up and does not remount it. Wait ends when the uploads are done, then the drive comes back on the same letter. Pressing Enter twice quickly asks only once. KNOWN: if you decline to stop an rclone started outside the app, the drive can come back on another letter.
Result: ____

**V8. First start and empty states.** Steps: use an empty rclone config; then a config with accounts but no drives; then temporarily rename rclone.exe's location in Settings so it is not found; then lock the config with a password and cancel the prompt.
Expected: the list says what to do next with one button: "Add your first account", "Add drive", "Open Settings", "Try again" for an unreadable account list. Nothing is shown while the first read is still running. Add drive is greyed until an account exists.
Result: ____

---
## 10. Transfers page
WARNING: jobs really run. Copy a large local folder to a temp folder.

**T1. Order and filters.** Steps: queue two jobs, make a third fail (copy from a folder that does not exist), read a large file from a connected drive. Open Transfers. Click All, Running, Failed, Finished.
Expected: "Needs attention" (failed) first, then "Now" (running, drive reads, waiting), then the finished files table. Running shows no table. Cards appear even if the page was closed when the jobs started. The counts under "Transfers" and on the side-bar item match.
Result: ____

**T2. Actions.** Steps: Retry, Details and Remove on the failed card; Stop on a running one; Cancel on a waiting one; Keep a copy on this PC and Disconnect on a drive card (Cancel the confirmation).
Expected: each does what it says. Details has no password or token. Disconnect shows the pending-uploads prompt when uploads wait.
Result: ____

## 11. Accounts page
**A1. List and tiles.** Steps: open Accounts with accounts that have no drive, one drive, several drives, a failed drive, and a very long name. Filter, then use only the keyboard.
Expected: each row says its state in words; long names end in "..."; the empty filter box shows "Filter accounts"; arrows move between rows and between tiles; Enter does the tile's button; the menu button works.
Result: ____

**A2. Header and settings.** Steps: Add drive, Test connection, Edit, the "..." menu (Reconnect only for sign-in accounts, Duplicate, Remove account: choose Cancel). Click "Show" on Account settings.
Expected: each works; passwords and tokens show as hidden; a job line opens the Jobs page.
Result: ____

## 12. Add drive panel
**P1. Open and close.** Steps: Add drive from Drives, from an account and with Ctrl+N. Close with Esc, X and Cancel. Move and resize the main window first.
Expected: the panel covers the right edge of the window; focus starts in Folder; the line under it says what an empty folder means; Esc closes it even from a drop-down.
Result: ____

**P2. Fields.** Steps: Browse a folder; pick each "Keep files on this PC" choice; open Advanced, type a bad size ("10GB") and press Add drive. Edit an existing drive that has cache mode "minimal" or custom values and press Save without changes.
Expected: the folder is filled in; only free letters are listed; the bad box gets focus with a message; the unchanged drive keeps every value.
Result: ____

**P3. Theme.** Steps: with the panel open, change the Windows theme.
Expected: the whole panel and the window follow; all text stays readable.
Result: ____

## 13. Words and tray
**W1.** Steps: read every page, dialog, tray menu and balloon during a normal day.
Expected: "account" and "drive" everywhere; no "mount", "remote" or "service" outside the rclone terminal, rclone.conf, rclone's own error text, the Log page and the command line.
Result: ____

**W2. Status line.** Steps: make one connected drive stop answering.
Expected: the bottom line counts it as not connected, the same as the Drives page.
Result: ____

## 14. Connect wizard
"Add account" opens a window with five steps. You need an SSH server you may safely write to and delete from, an SSH key file for it, and its password if it allows one.
WARNING: these checks upload and delete real files. Use a test folder on the server and a copy of some files on this PC. Never point a sync at a folder you care about.

**N1. Key the server refuses.** Steps: Accounts > Add account > "A server over SSH (SFTP)" > Next. Enter the address, port and user name. Choose "SSH key file" and pick a key the server does not accept, one with its `.pub` file beside it. Press "Test sign-in". Press "Copy" and paste into Notepad.
Expected: "The server refused this key. Add the public key below to ~/.ssh/authorized_keys on the server, then test again." The public key is shown under it. "Copy" changes to "Copied" and Notepad shows the same line. Next stays off. Add that line to the server and test again: "Connected in … ms" and Next turns on.
Result: ____

**N2. Wrong key file.** Steps: on the sign-in step, use Browse… to pick the `.pub` file, then a PuTTY `.ppk` file, then any text file. Do not press Test.
Expected, under the box, in this order: "This is the public half. Pick the file without .pub at the end." then "rclone cannot read PuTTY keys. In PuTTYgen use Conversions > Export OpenSSH key." then "This does not look like an SSH private key." Next stays off each time.
Result: ____

**N3. Password sign-in.** Steps: choose "Password", enter it, press Enter.
Expected: Enter tests the sign-in and does not go to the next step. "Connected in … ms", and Next turns on. With a wrong password: "The server refused this user name or password. Check them, then test again."
Result: ____

**N4. Encrypted key.** Steps: pick a key that has a passphrase. Press "Test sign-in" with the passphrase box empty, then enter it and test.
Expected: a "Key passphrase" box appears when the key is picked. Empty: "Enter the key's passphrase." With the right one: "Connected in … ms".
Result: ____

**N5. Cancel takes the account back.** Steps: note the name in "Name this account". Test until "Connected", then press Cancel. Do it again and close with the X, and once with Esc.
Expected: the window closes and the Accounts page has no account of that name. No red message at the bottom saying it could not be removed.
Result: ____

**N6. Cancel while the test is running.** Steps: enter the address `192.0.2.1` (nothing answers there), any user and key, press "Test sign-in", and press Cancel while it says "Testing sign-in…".
Expected: the window closes without waiting long, and no account `192.0.2.1` is on the Accounts page, also after Refresh. If you let the test run instead, it says "Cannot reach 192.0.2.1 on port 22. Check the address, the port and your connection."
Result: ____

**N7. A name that is taken is never overwritten.** Steps: (a) fill in the sign-in, type the name of an existing account in "Name this account" and press "Test sign-in". (b) Close the window. Open "Terminal" (Accounts page), then open Add account, and only then type `rclone config create clash local` in the terminal. In the window, fill in the sign-in, name it `clash`, press "Test sign-in", then Cancel.
Expected: (a) "An account named '…' already exists." (b) "Sign-in failed: An account named "clash" already exists." After each, the old account is unchanged (for (b), `rclone config show clash` still says `type = local`). Remove `clash` afterwards.
Result: ____

**N8. Host key is remembered.** Steps: add a new account with the wizard and finish it. In "Terminal" run `rclone config show NAME` (the account's name). Then select the account and press "Test connection".
Expected: the output has `pin_host_key = false` (the pin is for the first login only) and a `host_keys =` line with the server's key. The second connection works ("Connected in …") and the `host_keys` line is the same. With rclone older than 1.75, the sign-in step instead says "This rclone is older than 1.75, so it does not remember the server's identity." and Test still works. Do not paste the output anywhere: it can hold your password.
Result: ____

**N9. No sync into the home folder.** Steps: on "Pick the server folder" press "Browse the server…", then "Use this folder" without selecting one. On the next step choose "Keep a folder on the server in sync with this PC".
Expected: the box says "Home folder". The sync choice shows in red "Pick a folder on the server. Syncing into the home folder can delete other files there." Next is off. "Open as a drive" and "Copy a folder to the server once" are still allowed.
Result: ____

**N10. Sync shows what it deletes.** Steps: put a file in a test folder on the server that is not in your folder on this PC. Run the wizard: pick that server folder, choose sync, pick your folder, press Next. Press Enter.
Expected: "Checking what will change…", then in red "1 file on the server will be deleted" and a warning starting "Sync will DELETE files at". The button says "Upload … files, delete 1" (or "Delete 1 file"). Enter does nothing; only a click starts it. Press Cancel: the file is still on the server, and no job was saved. Run it again and click the button: the Jobs page has "Upload to NAME", it runs, and the file is gone.
Result: ____

**N11. Sync that only removes an empty folder.** Steps: after a sync so both sides match, make an empty folder inside the server folder (`rclone mkdir NAME:test/empty` in "Terminal", with your names). Run the wizard again with sync to the same folders.
Expected: in red "1 folder on the server will be deleted", the button says "Delete 1 folder", and Enter does nothing. The warning below it starts "Sync will DELETE folders at". If some file is reported as an upload although nothing changed, note it.
Result: ____

**N12. Finish as a drive.** Steps: choose "Open as a drive", pick a free letter, Next, press "Connect drive X:".
Expected: the window closes, the drive appears in File Explorer showing the folder you picked, and the Drives page says "Connected". It is not set to start with Windows.
Result: ____

**N13. Folder picker on this PC.** Steps: choose copy or sync, type a folder that does not exist and press Next. Then press "Browse…" next to "Folder on this PC" and pick a folder; open it again and press Cancel.
Expected: "This folder does not exist on this PC." and the step does not change. The Windows folder window is titled "Choose the folder on this PC". The picked folder fills the box and the message goes. Cancel in the Windows window changes nothing. When it opens again it starts in the folder in the box.
Result: ____

**N14. Browser sign-in service.** Steps: choose "Cloud storage (Google Drive, Mega, and so on)" > Next, pick a service that signs in through the browser (such as Google Drive), name it, create it, answer Yes and sign in. Then repeat and answer No.
Expected: Yes: the window opens again at "Step 3 of 5", "Pick the server folder", with Back off and no "Use the full form"; Browse lists the service's folders. No: the window does not open again, and the account is on the Accounts page. Cancel in the reopened window keeps the account.
Result: ____

**N15. 150 % display scale.** Steps: set Windows display scale to 150 %, start the app again, and go through all five steps, including the FTP note on step 1, the refused-key view (N1) and a review with deletes (N10).
Expected: the window fits on the screen, no text or button is cut off or overlaps, and Back, Next and Cancel are always visible.
Result: ____

## 15. Permanent delete
You need a MEGA or Google Drive account with a test folder you may delete from. The tests cannot prove the flags against those services.
WARNING: files deleted with the box ticked cannot be brought back. Use only a test folder with copies of files.

**H1. The bin is skipped.** Steps: put `a.txt` and `b.txt` in a local folder and copy both to the test folder. Delete `b.txt` locally. Make a Sync job from the local folder to the test folder, tick "Delete permanently (skip the recycle bin)", untick Dry-run, press Start and answer Yes. Then open the service's bin (MEGA Rubbish bin, Google Drive Trash) in the browser.
Expected: the box says "Applies to Mega at the destination." (or Google Drive). The question names the test folder and says the files "cannot be recovered". `b.txt` is gone from the test folder and is not in the bin.
Result: ____

**H2. Unticked, the bin is used.** Steps: repeat H1 with `c.txt` and the box unticked.
Expected: no "cannot be recovered" line in the question. `c.txt` is in the bin.
Result: ____

**H3. Where it is not offered.** Steps: in the job window pick each of these as the destination: a Dropbox account, an SFTP account, (Local disk). Then pick Check, Cryptcheck and Bisync as the operation.
Expected: for Dropbox, SFTP and Local disk the box is off and greyed, with "rclone has no permanent delete option for Dropbox; it deletes the way Dropbox normally does." or "... already deletes permanently." under it. For Check, Cryptcheck and Bisync the box and its note are hidden. Nothing is ticked by itself when you go back to the MEGA account.
Result: ____

**H4. Schedule, list and Run for real.** Steps: tick the box, set Runs to Every day, press Save. Look at the job on the Jobs page. Then tick Dry-run, Start, and on the finished preview card press "Run for real", then press Enter.
Expected: Save asks first, ends with "Scheduled runs do not ask again.", and Enter answers No. The job card reads "... · permanent delete". "Run for real" asks again with "cannot be recovered", and Enter cancels it.
Result: ____
