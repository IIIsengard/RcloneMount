# RcloneMount redesign: audit and proposal

November 2026. Design exploration only: no product code was changed.

**The short version.** The app already knows the things competitors get wrong: whether a drive is really alive, how many uploads are still on this PC, what failed and why. The screens hide that knowledge. Problems appear as small grey text or a coloured dot. Keyboard users cannot reach the tabs or the Add button. A new user's first screen is blank. I recommend **Direction A, "Drive list"**: one list of drive letters, with problems first. Some fixes in the quick-wins list can ship this week without any redesign.

## How I looked

- I rendered the real `MainForm` and dialogs off screen from a throwaway git worktree, with made-up data, in light and dark. The real data folders were redirected to a temp folder, as the test suite does. No rclone process started and nothing was mounted. The app's `Load` step never ran.
- The screenshots are in `screens/`. File names are `main-<tab>-<theme>.png`, `dlg-<dialog>-<theme>.png` and `tray-menu-<theme>.png`.
- The window is 1120 × 640 and was captured at 100 % scaling.
- Some states did not come from the app, because no mounts were running in my render. I set the mount statuses, free space, transfer rates and status-bar text myself. Where the screenshots show "No mounts configured", "(Idle)" in the tray menu or a grey status dot, that comes from my test setup, not from an app bug.
- Method: a design review only. WinForms is native, so the web detector cannot check the app itself. I did run it on my HTML mockups. Nobody could answer questions during this review, so I took the product facts from the brief. There is no PRODUCT.md file.

## Audit: what hurts users most

Score against Nielsen's 10 usability heuristics: **21 of 40 ("acceptable": solid engine, the screens need work).** Visibility of status 2, plain language 2, control and exits 3, consistency 2, error prevention 3, recognition 2, efficiency 1, minimalism 2, error recovery 2, help 2.

Findings, ranked by impact on users:

1. **The first screen is blank (P1).** A new user with no accounts sees an empty right pane: see `main-empty-mounts-light.png`.
   - The empty-state label exists, but in my render it was 0 px wide. A FlowLayoutPanel gives a `Dock=Top` child the width of its widest sibling, and every sibling is hidden.
   - Its text says to click "+ New remote", but no such button exists. The only way in is a bare "+" glyph at the bottom left.
   - Competitors win or lose users on the first drive. Here we show nothing.
2. **Keyboard and screen-reader users are locked out of the basics (P1).**
   - A tab-order dump of the Mounts tab shows that the six pill tabs and the rail buttons (+, −, refresh, config, terminal) all have `TabStop = false`.
   - The service rows can take focus, but they have no accessible name (Narrator reads "▶") and no list role. They do nothing on Enter or the arrow keys, and they show no focus mark.
   - The main window has no keyboard shortcuts at all.
3. **Small grey text fails contrast in both themes (P1).** I checked these pairs against WCAG AA, which needs 4.5:1 for normal text:

   | Used for | Light | Dark |
   |---|---|---|
   | Service subtitles, mount details, section headings, empty states (TextTertiary) | **2.2–2.6:1** | **2.9–3.7:1** |
   | "Auto-mounted" pill text (green on green tint) | **2.9:1** | 6.1:1 |
   | White text on amber "Remove" and "Unmount anyway" buttons | **3.5:1** | **2.2:1** |
   | White text on the blue button | 5.2:1 | **3.7:1** |
   | "2 uploads pending" (amber text) | **3.5:1** | 7.7:1 |

   `ThemeContrastTests` checks only the banner link.
4. **Problems are hard to see and harder to fix (P1).** The app's best safety feature, the watchdog that detects a drive that looks connected but has stopped answering, is undersold. That exact failure is RaiDrive's most common forum complaint.
   - A failed job reads "— failed" in the same small grey as "ok": see `main-jobs-*.png`.
   - On Transfers, the failed run sorts last. It is cut off at the bottom of its box, with its buttons hidden: see `main-transfers-*.png`.
   - A drive that failed to auto-mount shows a grey "Auto" pill, the same as a healthy idle drive: see `main-mounts-sftp-*.png`.
   - In the account rail, status is a coloured dot and nothing else.
5. **Text overlaps at the busiest moment (P2).** On a drive that is uploading and shows its free space, "2 uploads pending ↕ 11.3 MB/s" draws over "11.0 GB / 15.0 GB": see `main-mounts-light.png`.
6. **Too many equal buttons, with destructive ones next to everyday ones (P2).**
   - Each mount row has Unmount, Open, Edit and Remove, all in the same style.
   - The account header adds Test, Duplicate, Edit and Remove.
   - Nothing is marked as the main action, and Remove sits beside Edit.
   - The "−" button that removes a service is one slot away from "+".
7. **rclone's words leak into everyday screens (P2).**
   - Examples: "VFS full", "Extra flags", "A bare number is KiB", and rclone's raw field names and help text in Add remote (`client_id`, `env_auth`, `service_account_file`), in `dlg-add-remote-*.png`.
   - Transfer rows show rclone-style command lines in monospace.
   - One thing has four names: SERVICES, remote, service and "Choose service".
   - The Google Drive form says "You don't need to fill anything in". After the user does that, the main screen warns about the shared Google key.
8. **The setting toggles look like buttons (P2).**
   - In Settings, the "Check for Updates" toggle sits a few rows from the "Check for Update" button, and they look the same.
   - The on state is only a faint tint.
   - In my render every toggle looked off. `ApplyEnabledStyling` repaints them after their state is set. The startup code sets the state again, so in real use it probably shows; I could not check.
9. **The Add Mount and Transfer dialogs show everything at once (P2).**
   - Add Mount: every cache field has equal weight, "Auto-mount at startup" is off by default, the button says "OK", and there is no folder browser for the path.
   - Transfer: schedules are typed as text ("daily 03:00 · every 6h"), and source and destination both default to the same account.
   - Dry-run on by default is a good choice.
10. **Gaps in dark mode (P3).**
    - The tray menu stays light.
    - The AWS logo almost disappears on the dark background.
    - Empty text boxes with placeholder text look disabled (Transfer and Filters dialogs).
    - The Filters box has a white scrollbar.
11. **Polish (P3).**
    - Unicode glyphs stand in for icons (+ − ⟳ ≡ >_).
    - The drive letter is drawn in Courier.
    - In the Filters dialog, the help label overlaps the text box (`dlg-filters-*`).
    - Choose service opens with the first item preselected (Backblaze B2 in my test list), and the popular services are not listed first.

**What works and should stay:**

- The safety wording is excellent. The Remove confirmation says the files stay in Google Drive. The pending-uploads dialog explains the risk and offers Wait.
- The status data is rich and honest: Detached, uploads pending, free space and live rate.
- Light and dark are consistent, the title bar follows the theme, and the colours live in one file (`UI/Theme.cs`), so palette fixes are cheap.

## What comparable apps teach

| App | Layout | Praised | Complaints | Lesson for us |
|---|---|---|---|---|
| RaiDrive | Flat list of drives, a Connect button per drive, badges for auto-connect and read-only ([docs](https://docs.raidrive.com/en/gui/options/reconnect-at-signin/)) | Cloud storage in Explorer like a network drive ([G2](https://www.g2.com/products/raidrive/reviews)) | Drives look connected but don't work ([forum](https://with.raidrive.com/t/drives-not-connecting-after-reboot/6264)). No reconnect after a network drop ([forum](https://with.raidrive.com/t/reconnect-drives/7969)). Ads and account limits in the free plan ([Capterra](https://www.capterra.com/p/185885/RaiDrive/reviews/)) | Show true health and recover on its own. Free with no limits is a selling point. |
| Mountain Duck | Tray menu is the app. Bookmarks with a filter. Three status lights. An Activity submenu to track and cancel. Notifications offer Retry or Disconnect ([docs](https://docs.mountainduck.io/mountainduck/interface/)) | Stable and fast ([Capterra](https://www.capterra.com/p/192461/Mountain-Duck/reviews/)) | Wants transfer progress easier to see (same source) | Activity one click from the tray. Notifications you can act on. |
| CloudMounter | Simple account list | Easy ([Capterra](https://www.capterra.com/p/153524/CloudMounter/reviews/)) | Windows is second-class, with few providers ([Cloudwards](https://www.cloudwards.net/cloudmounter-review/)) | Windows-native polish is a gap we can own. |
| ExpanDrive | Account list with Open, Eject and Remove one click away ([Softpedia](https://www.softpedia.com/reviews/windows/ExpanDrive-Review-458543.shtml)) | Simple | Older reviews only | Keep the common actions one click away. |
| RcloneView | Two-pane explorer, job manager, compare before sync ([HN](https://hn.svelte.dev/item/44658960), [forum](https://forum.rclone.org/t/rcloneview-v0-3-folder-comparison/49607)) | Helpful GUI | Closed source, privacy worries, connection bugs ([forum](https://forum.rclone.org/t/introducing-rcloneview-a-gui-front-end-for-rclone/47710?page=2)). Scheduling in a paid tier ([AlternativeTo](https://alternativeto.net/software/rcloneview/about)) | Preview before a destructive sync. Open source and free scheduling are our edge. |
| RClone Manager | Dashboard cards, tray ([forum](https://forum.rclone.org/t/rclone-manager-a-new-cross-platform-user-frienly-gui/53051)) | "Finally great gui app" | "Hard to figure out". Ignored an existing rclone.conf. A window flashed on Windows. | Be obvious, and say plainly that we use the user's own rclone.conf. |
| Rclone Browser | Classic list UI | Dry-run option | Unmaintained. When editing a task you cannot change its endpoints ([Linux Mint](https://community.linuxmint.com/software/view/rclone-browser), [README](https://github.com/mmozeiko/RcloneBrowser/blob/master/README.md)) | Everything editable, always. |
| Air Explorer | Two-pane explorer | Many accounts in one place | Scheduler is in the Pro tier ([vendor](https://www.airexplorer.net/en/?p=7237)) | Free scheduling is a differentiator. |

**The gaps we can own:** health users can trust, problems first, plain words with the rclone details one click away, full keyboard and screen-reader access (no competitor advertises it), and Windows-native polish in both themes.

## Three directions

All three use the same palette. I checked every text pair at 4.5:1 or more and every control edge at 3:1 or more. They differ in layout, not colour. Each mockup is one self-contained HTML file in `mockups/`, rendered to a PNG beside it, with light and dark versions at 1120 × 640 in Segoe UI.

### A. Drive list (recommended): `mockups/a-drive-list.html`

- **Layout.** Left navigation (Drives, Transfers, Jobs, Accounts, then Log and Settings) replaces the pill tabs. The Drives page is a single list of every drive letter, grouped into Needs attention, Connected and Not connected.
- **Each row** shows a large letter tile, the account and path, a status in words, a free-space bar, one main button (Open, Connect, Reconnect now or Try again) and a "⋯" menu for the rest. Remove lives in that menu, away from everyday clicks.
- **The Google key warning** shrinks to a one-line notice with "Show me how".
- **Second screen: Transfers.** Failures come first with Retry and Details, then what is moving now, then today's history as a table.
- **Trade-offs.** It matches how people think ("my G: drive") and how RaiDrive and Mountain Duck list things. One list gives the simplest keyboard model. Accounts get their own page, so one more place to visit, but you only go there to set things up.
- **Effort: about 5–7 days.**
  - Cheap: left navigation (buttons in a panel, reusing the pill-tab logic), reusing `MountRow` painting with a new layout, `ContextMenuStrip` for the ⋯ menu (it already exists for right-click), and moving today's account rail and detail onto the Accounts page.
  - Needs custom code: a focusable row control with arrow, Enter, Space, Delete and Menu-key handling, a 2 px focus ring and an accessible name and role (about 150 lines).
  - Not realistic in WinForms: Mica or acrylic backgrounds and animated transitions. Neither is needed.
- **Keyboard.** Ctrl+1–6 switch pages. Ctrl+N adds a drive and Ctrl+F filters. In the list, Enter opens the drive, Space connects or disconnects it, Delete removes it (after a confirmation), and the Menu key opens ⋯.

### B. Accounts and drive tiles: `mockups/b-accounts-tiles.html`

- **Layout.** Today's model (account on the left, its drives on the right), fixed:
  - the account list states the problem in words ("1 not responding", "couldn't connect");
  - tabs are real keyboard tabs;
  - drives become Explorer-style tiles with a capacity bar;
  - a "Used by jobs" section links accounts to jobs.
- **Second screen: Add drive as a side panel.** It replaces the dialog full of rclone fields:
  - Folder, with a Browse button;
  - Drive letter, listing free letters only;
  - "Keep files on this PC": No / Only changes / Files you open, in plain words;
  - "Connect when Windows starts", on by default;
  - everything else under Advanced.
- **Trade-offs.** The least disruption, and the most reuse of today's code. It keeps a two-step path (account, then drive) even when each account has one drive. Tiles waste space beyond about six drives.
- **Effort: about 3–5 days.**
  - Cheap: tiles (a wrapping `FlowLayoutPanel`), the account list as an owner-drawn `ListBox` (keyboard support for free), and the side panel as a right-docked `Panel`.
  - The dimmed backdrop needs a darkened-screenshot trick, or can be skipped.
  - Dark `TabControl` theming is still a risk, so draw the tab strip yourself with `TabStop` and arrow keys.

### C. Tray first: `mockups/c-tray-first.html`

- **Layout.** The tray panel becomes the everyday surface: every drive with an on/off switch and an Open button, a status summary, live transfers with Stop and Retry, and an amber dot on the tray icon when something needs attention. The full window becomes a calm manager laid out like Windows Settings.
- **Trade-offs.** The fastest daily use, and it matches OneDrive and Windows 11 habits. It is the hardest part to build well in WinForms, and it adds a second surface to maintain and test.
- **Effort: about 9–13 days.**
  - The panel is a borderless always-on-top form placed beside the tray icon (`Shell_NotifyIconGetRect`).
  - It must handle a taskbar on any edge, per-monitor DPI, closing when focus leaves, and keyboard entry with Win+B.
  - Switches need a custom control; .NET 11 adds a toggle look for `CheckBox`, but it is in preview.
  - There is no acrylic.

## Recommendation

**Build A. Add C's tray panel later as a separate project:** it can list the same drive rows.

- A puts the app's real strength, honest health and recovery, at the top of the main screen.
- It fixes the keyboard and screen-reader problems with one well-built list.
- It keeps one window.
- It is a medium-sized change in WinForms with no tricks.

Choose B only if you need the smallest step this release; it keeps the two-click path and the dot-only habit risks coming back.

## Quick wins without a redesign

1. Fix the overlap in the mount row: the space label and the rate/pending text share a band. File: `UI/MountRow.cs`.
2. Fix the palette in `UI/Theme.cs`, and add every changed pair to `ThemeContrastTests`:
   - TextTertiary: #646A74 (light), #959BA6 (dark);
   - Good text: #157A3A (light);
   - destructive buttons: red #B42318 with white text, or dark text on amber;
   - dark blue button fill: #2F6FE0.
3. Make the first-run state real:
   - fix the zero-width empty label (give it a width instead of `Dock`);
   - show an "Add your first account" button and one sentence on what happens next;
   - fix the "+ New remote" wording.

   File: `MainForm.MountsTab.cs`.
4. Keyboard and screen-reader basics:
   - pill tabs: `TabStop = true`, plus Ctrl+Tab and Ctrl+1–6;
   - rail buttons: `TabStop = true`, with text labels or at least an `AccessibleName`;
   - `RemoteRow`: name plus status as its accessible name, the ListItem role, Enter/arrow keys and a focus rectangle.
5. Make failures loud:
   - "failed" in the red colour with an icon in `JobRow`;
   - failed runs first in `RefreshActiveList`;
   - a drive whose auto-mount failed shows "Failed: <reason>" instead of "Auto";
   - words next to the rail dot ("2 of 3 running").
6. Pick one word, "account" or "remote", and use it everywhere. Make "Add Mount" and "+ Add mount" match.
7. Settings:
   - make the toggles look like toggles (themed `CheckBox`), or at least add "On"/"Off";
   - rename the toggle to "Check for updates at startup";
   - stop `ApplyEnabledStyling` from repainting toggle state.
8. Add Mount:
   - "Auto-mount at startup" on by default;
   - the cache fields under "Show advanced";
   - the button says "Add mount".
9. Choose service: Google Drive, OneDrive and Dropbox first, with no preselected item.
10. Icons and fonts:
    - draw the drive letter in Segoe UI Semibold;
    - replace the glyph buttons with Segoe Fluent Icons (Windows 11) or Segoe MDL2 Assets (Windows 10). Both are system fonts, so there are no files to ship.
11. Dark mode:
    - theme the tray menu (a ToolStrip renderer with custom colours);
    - add a dark variant of the AWS logo;
    - fix the placeholder text boxes.

    .NET 10 made `Application.SetColorMode` stable, and it themes native scrollbars and controls ([Microsoft Learn](https://learn.microsoft.com/dotnet/desktop/winforms/whats-new/net100#dark-mode)). It is worth a test spike, because it could replace some of the hand theming.
12. Swap the tray icon for one with an amber dot while a drive needs attention. It is one `NotifyIcon.Icon` change and a big gain in visibility.
13. Filters dialog: move the help label so it does not overlap the text box.

## What I could not verify

- **The real running app.** Startup never ran, so all statuses were set by me. I did not see real rclone output, real mounts, reconnect behaviour or flicker.
- **Toggle state after a real start.** See finding 8.
- **High DPI and Windows 10.** Everything was captured at 100 % on Windows 11.
- **Narrator end to end.** I inspected the accessibility tree, not a live screen-reader session.
- **Capture artifacts.**
  - The black strip on the right and bottom edges of the window screenshots is the invisible resize border.
  - Repeated lines in the dark Log screenshot come from my reused temp log.
  - The "next run" times in `main-jobs-*.png` come from test jobs with no last-scheduled time. Don't read them as a scheduler bug.
  - The tray menu was drawn off screen.
- **Competitor claims.** They come from reviews, forums and vendor documents; some are dated or written by the vendor. I did not install any competitor.
- **Effort figures.** These are estimates for one developer, including tests. They are not measured.
