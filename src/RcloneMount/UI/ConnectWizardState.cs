using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using RcloneMount.Models;
using RcloneMount.Services;

namespace RcloneMount.UI
{
    public enum WizardGoal { Drive, CopyOnce, KeepInSync }

    public enum WizardStep { Kind, SignIn, Folder, Goal, Review }

    // What the connect wizard has collected so far, and which steps may be left. No controls here.
    public sealed class ConnectWizardState
    {
        public string Account { get; set; } = "";
        public string Host { get; set; } = "";
        public string PortText { get; set; } = "22";
        public string User { get; set; } = "";
        public bool UseKey { get; set; } = true;
        public string KeyFile { get; set; } = "";
        public string Passphrase { get; set; } = "";
        public string Password { get; set; } = "";
        public bool LoginTested { get; set; }
        public string? ServerFolder { get; set; } // "" is the home folder; null is not chosen yet
        public WizardGoal? Goal { get; set; }
        public string LocalFolder { get; set; } = "";
        public string DriveLetter { get; set; } = "";
        public string JobName { get; set; } = "";

        private const int MaxNameLength = 64;

        // null when the account name can be used.
        public string? NameError(IEnumerable<string> takenNames)
        {
            var name = (Account ?? "").Trim();
            if (name.Length == 0) return "Enter a name for this account.";
            if (name.Length > MaxNameLength) return $"Use {MaxNameLength} characters or fewer.";
            if (!name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '_' or '-' or '.'))
                return "Use only letters, digits, spaces, _ - and .";
            if (name[0] == '-') return "The name cannot start with -."; // rclone would read it as a flag
            if (takenNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                return $"An account named '{name}' already exists.";
            return RcloneRemote.DriveLetterError(name);
        }

        // A sync into the server's home folder can delete a website, so it is refused.
        public string? FolderError =>
            Goal == WizardGoal.KeepInSync && AtOrAboveHome(ServerFolder)
                ? "Pick a folder on the server. Syncing into the home folder can delete other files there."
                : null;

        // Every spelling of home ("", "/", "//", ".", "~/", "site/..") and the folders above it ("../.."). A path that
        // goes up and then into a named folder ("../../var/www") ends somewhere else.
        private static bool AtOrAboveHome(string? folder)
        {
            int depth = 0, lowest = 0;
            foreach (var part in (folder ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                depth = part switch { "." => depth, ".." => depth - 1, "~" when depth == 0 => 0, _ => depth + 1 };
                lowest = Math.Min(lowest, depth);
            }
            return depth <= 0 && depth == lowest;
        }

        // The path's shape only, so it can run on each key. A relative path would be read against the app's folder.
        public string? LocalPathError =>
            string.IsNullOrWhiteSpace(LocalFolder) ? "Choose the folder on this PC."
            : !Path.IsPathFullyQualified(LocalFolder) ? "Enter the folder's full path, or use Browse."
            : null;

        // null when the folder on this PC can be uploaded from. It asks the disk, and an unreachable network path takes
        // seconds to answer: call it when the user commits (Next, Browse), not while typing.
        public string? LocalFolderError =>
            LocalPathError ?? (Directory.Exists(LocalFolder) ? null : "This folder does not exist on this PC.");

        public bool CanLeave(WizardStep step, IEnumerable<string> takenNames) => step switch
        {
            // LoginTested first: it is false while the user types, so the key file is not read on every key.
            WizardStep.SignIn => LoginTested
                && NameError(takenNames) is null
                && SftpAccount.EndpointError(Host, PortText) is null
                && !string.IsNullOrWhiteSpace(User)
                && SecretOk(),
            WizardStep.Folder => ServerFolder is not null,
            WizardStep.Goal => Goal is { } g && FolderError is null
                && (g == WizardGoal.Drive ? !string.IsNullOrEmpty(DriveLetter) : LocalPathError is null),
            _ => true,
        };

        private bool SecretOk()
        {
            if (!UseKey) return !string.IsNullOrEmpty(Password);
            if (string.IsNullOrWhiteSpace(KeyFile)) return false;
            var check = SshKeyInspector.Inspect(KeyFile);
            return check.Kind == SshKeyKind.Private && (!check.Encrypted || !string.IsNullOrEmpty(Passphrase));
        }

        // The form calls this whenever a sign-in field changes: the tested login no longer applies.
        public void Invalidate() => LoginTested = false;
    }

    // What a dry run would do. Total counts the files uploaded, the files deleted and the folders removed;
    // a folder date or an empty folder made is no change the user is told about.
    public sealed record WizardPreviewResult(int Total, int Deletes, int FolderDeletes = 0);

    // The wording of the review step's button and warning, from the dry-run counts.
    public static class WizardPreview
    {
        // From rclone's words ("copy", "delete", "remove directory", …).
        public static WizardPreviewResult FromDryRun(IReadOnlyList<DryRunAction>? actions)
        {
            int uploads = 0, deletes = 0, folders = 0;
            foreach (var a in actions ?? Array.Empty<DryRunAction>())
                switch (a.Verb.ToLowerInvariant())
                {
                    case "delete": deletes++; break;
                    case "remove directory": folders++; break;
                    case "update modification time" or "set directory modification time" or "make directory": break; // nothing uploaded or lost
                    default: uploads++; break; // a copy, or a word this app does not know: still a change
                }
            return new(uploads + deletes + folders, deletes, folders);
        }

        // The deleted folders are named only when no file is: emptied folders go with their files.
        public static string ButtonText(WizardGoal goal, int uploads, int deletes, string driveLetter, int folders = 0)
        {
            if (goal == WizardGoal.Drive) return $"Connect drive {driveLetter}";
            if (deletes == 0 && folders > 0) return uploads > 0 ? $"Upload {Files(uploads)}, delete {Folders(folders)}" : $"Delete {Folders(folders)}";
            if (uploads > 0 && deletes > 0) return $"Upload {Files(uploads)}, delete {deletes}";
            if (uploads > 0) return $"Upload {Files(uploads)}";
            if (deletes > 0) return $"Delete {Files(deletes)}";
            return "Save job";
        }

        public static string? DeleteNotice(int deletes, int folders = 0) =>
            deletes > 0 ? $"{Files(deletes)} on the server will be deleted"
            : folders > 0 ? $"{Folders(folders)} on the server will be deleted" : null;

        private static string Folders(int n) => n == 1 ? "1 folder" : $"{n.ToString(CultureInfo.InvariantCulture)} folders";
        private static string Files(int n) => n == 1 ? "1 file" : $"{n.ToString(CultureInfo.InvariantCulture)} files";
    }
}
