# Connect wizard: design

Status: **approved 2026-12-15** ("build it"). Next: implementation plan.

## Why

Connecting a server with an SSH key and publishing files to it is not logical for a new user.
A technically confident user struggled. The problem is the whole path, not only the SFTP form.

## Where the current flow breaks

1. Nothing helps choose between FTP and SFTP. An FTP account saves without complaint, then fails
   later with a network error.
2. Saving an account leads nowhere. Accounts, drives and jobs are separate pages.
3. The SFTP form shows raw rclone setting names, the key path is typed by hand, and saving does
   not test the login.
4. The job window has a browse button only for folders on the PC. A server folder is typed by
   hand, and an empty one means the server's home folder. A sync there can delete a website.
5. New jobs have dry run ticked. The run reports "Success (dry-run)" and nothing is uploaded.
6. Removing an account breaks its job. Recreating the account does not reconnect it.
7. SFTP does not check the server's identity unless `known_hosts_file` is set.

## Approaches

- **A. Patch the screens.** Smallest. The order of steps stays confusing.
- **B. One guided setup.** Includes A and leads from start to finish. Recommended.
- **C. Rebuild the app around connections.** Clearest, by far the most work.

The user then asked about a wizard, which is the shape proposed here for B. They have not yet
confirmed it.

## Proposed wizard

One window with Back and Next. Next works only once the step is complete.

1. **What are you connecting to?** Server, Google Drive, Mega and so on. For a server, SFTP is
   tried first.
2. **Sign in.** Server, port, user, then SSH key or password. The key file has a Browse button
   that opens the `.ssh` folder. The login is tested before the user can continue.
3. **Pick the server folder** by browsing to it.
4. **What should happen?** Open as a drive, copy a folder once, or keep a folder in sync. The last
   two also ask for the folder on the PC.
5. **Check and finish.** A preview shows what will change. The button says what it does, for
   example "Upload 7 files, delete 2". This replaces the dry run tick box in the wizard.

Rules:

- "Add account" and first run open the wizard.
- "Use the full form" keeps today's screen for experienced users.
- Cancel leaves nothing half-made behind.
- A sync that would delete files says so in step 5, before anything happens.
- A `.pub` or PuTTY `.ppk` file says what is wrong and what to pick instead.
- A refused key shows the public key with a Copy button and where to add it on the server.
- The server's identity is remembered on first connect.

## Key file detection (step 2)

The wizard reads the first line of the chosen file, not the extension:

| First line | Result |
|---|---|
| `-----BEGIN OPENSSH PRIVATE KEY-----`, `-----BEGIN RSA/EC PRIVATE KEY-----`, `-----BEGIN PRIVATE KEY-----` | Accept. |
| Same, with `ENCRYPTED` or `Proc-Type: 4,ENCRYPTED` | Accept and ask for the passphrase (`key_file_pass`). |
| `ssh-ed25519 …`, `ssh-rsa …`, `ecdsa-sha2-… …` (public key, usually `.pub`) | Refuse: "This is the public half. Pick the file without `.pub`." |
| `PuTTY-User-Key-File-` (`.ppk`) | Refuse: "rclone cannot read PuTTY keys. In PuTTYgen use Conversions > Export OpenSSH key." |
| Anything else | Refuse: "This does not look like an SSH private key." |

Hardware-token keys (`-sk`), ssh-agent and Pageant use `key_use_agent`. The agent option is a
checkbox in the full form only. PKCS#8 and `-sk` support are untested in rclone v1.76.1.
Certificates (`-cert.pub`, `pubkey` option) are not in the wizard.

## Not included

Creating keys, installing them on the server, importing SSH config or PuTTY sessions.

## Reuse

The existing folder picker (`RemoteFolderDialog`), connection test
(`RcloneConfigService.TestConnectionAsync`), browser sign-in and sync warning
(`TransferDialog.RunWarning`).

## Still to check

- Checked 2026-12-15 (rclone v1.76.1): rclone does not read `.ppk` keys. A PuTTY-format file fails with
  "failed to parse private key file: ssh: no key found". The test used a hand-made file in PuTTY
  layout, not a real key from puttygen.
- Checked 2026-12-15 (rclone v1.76.1): `--sftp-pin-host-key` exists ("Pin the server host key on first
  connection (Trust On First Use)"). Without it or `known_hosts_file`, rclone prints "No host key
  validation is being performed". Still to check: the first rclone version that has it, and where
  the pinned key is stored.
- The screens as a first-time user sees them. The findings come from code and one real session.
